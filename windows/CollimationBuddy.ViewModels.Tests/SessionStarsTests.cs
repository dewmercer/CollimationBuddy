// windows/CollimationBuddy.ViewModels.Tests/SessionStarsTests.cs
// Purpose:
//   Tests of the star guide: suggestions, location, syncing and slewing, and when slewing is refused.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using static CollimationBuddy.ViewModels.Tests.UiThread;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="ScopeSession"/>'s star guide. The fixture's clock starts on a winter night in London.</summary>
public class SessionStarsTests
{
    /// <summary>Runs a test with a fixture on the UI thread.</summary>
    /// <param name="body">The test.</param>
    /// <returns>The running test.</returns>
    private static Task Run(Func<SessionFixture, Task> body) => RunAsync(async ui =>
    {
        using var f = new SessionFixture(ui);
        await body(f);
    });

    /// <summary>A connected session that knows where it is.</summary>
    /// <param name="f">The fixture.</param>
    /// <returns>The session and the mount.</returns>
    private static async Task<(ScopeSession Session, FakeMount Mount)> Ready(SessionFixture f)
    {
        var (s, mount) = await SessionMountTests.Connect(f);
        await s.UpdateLocationAsync();
        return (s, mount);
    }

    /// <summary>Suggestions need a location, stay within the limits, and follow the sky every 30 seconds.</summary>
    [Fact]
    public Task SuggestionsFollowTheSky() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        Assert.Empty(s.StarGuide.Suggestions);
        await s.UpdateLocationAsync();
        Assert.NotEmpty(s.StarGuide.Suggestions);
        Assert.False(s.StarGuide.SunIsUp);
        Assert.All(s.StarGuide.Suggestions, x => Assert.InRange(x.Position.Altitude, 20, 70));
        StarGuideState before = s.StarGuide;
        f.Time.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(20);
        Assert.Same(before, s.StarGuide);
        f.Time.Advance(TimeSpan.FromSeconds(1.5));
        await WaitFor(() => !before.Equals(s.StarGuide));
        Assert.NotSame(before, s.StarGuide);

        s.SetStarAltitudes(40, 60);
        Assert.All(s.StarGuide.Suggestions, x => Assert.InRange(x.Position.Altitude, 40, 60));
        s.SetStarAltitudes(60, 40); // refused
        Assert.Equal((40.0, 60.0), (s.StarGuide.MinAltitude, s.StarGuide.MaxAltitude));
        s.SetStarAltitudes(-10, 200);
        Assert.Equal((0.0, 90.0), (s.StarGuide.MinAltitude, s.StarGuide.MaxAltitude));
        s.SetStarAltitudes(double.NaN, 50);
        Assert.Equal((0.0, 90.0), (s.StarGuide.MinAltitude, s.StarGuide.MaxAltitude));
        await s.FlushAsync();
        s = await f.CreateAsync();
        Assert.Equal((0.0, 90.0), (s.StarGuide.MinAltitude, s.StarGuide.MaxAltitude));
        Assert.Equal(new GeoLocation(51.5, -0.1), s.StarGuide.Location);
    });

    /// <summary>A failed request keeps the last location and says what is wrong.</summary>
    [Fact]
    public Task LocationFailureKeepsTheLastOne() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        await s.UpdateLocationAsync();
        f.Locate = () => Task.FromResult<(GeoLocation?, string?)>((null, "Location is off."));
        await s.UpdateLocationAsync();
        Assert.Equal("Location is off.", s.StarGuide.LocationProblem);
        Assert.NotNull(s.StarGuide.Location);
        f.Locate = () => throw new InvalidOperationException("No sensor.");
        await s.UpdateLocationAsync();
        Assert.Equal("Could not find this PC's location: No sensor.", s.StarGuide.LocationProblem);
        f.Locate = () => Task.FromResult<(GeoLocation?, string?)>((new GeoLocation(10, 20), null));
        await s.UpdateLocationAsync();
        Assert.Null(s.StarGuide.LocationProblem);
        Assert.Equal(new GeoLocation(10, 20), s.StarGuide.Location);
    });

    /// <summary>After a sync, Go turns the axes by the angle between the two stars.</summary>
    [Fact]
    public Task SyncThenSlew() => Run(async f =>
    {
        var (s, mount) = await Ready(f);
        StarSuggestion a = s.StarGuide.Suggestions[0], b = s.StarGuide.Suggestions[1];
        s.SlewToStar(b.Name);
        Assert.Equal("Sync first: centre one of these stars (the hand control's GOTO is quickest), then tap Sync on it.", s.StarGuide.Message);
        await s.SyncOnStarAsync(a.Name);
        Assert.Equal(new[] { a.Name }, s.StarGuide.SyncedStars);
        Assert.StartsWith($"Synced on {a.Name}. Slews to stars nearby should land close;", s.StarGuide.Message);
        s.SlewToStar(b.Name);
        Assert.Null(s.StarGuide.Message);
        await WaitFor(() => mount.Targets.Count == 2, "both axes");
        double turn = SkyMath.SignedDifference(b.Position.Azimuth - a.Position.Azimuth) / 360;
        Assert.Equal((0.25 + turn + 1) % 1, mount.Targets[MountAxis.Azimuth], 3);
        Assert.Equal((0.1 + (b.Position.Altitude - a.Position.Altitude) / 360 + 1) % 1, mount.Targets[MountAxis.Altitude], 3);
        s.ClearStarSyncs();
        Assert.Empty(s.StarGuide.SyncedStars);
        Assert.Null(s.StarGuide.Message);
        await s.ShutdownAsync();
    });

    /// <summary>Syncing and slewing need the mount and the location.</summary>
    [Fact]
    public Task RefusalsSayWhy() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        await s.SyncOnStarAsync("Vega");
        Assert.Equal("Connect to the mount first.", s.StarGuide.Message);
        s.ClearStarSyncs();
        s.SlewToStar("Vega");
        Assert.Equal("Connect to the mount first.", s.StarGuide.Message);

        var (connected, mount) = await SessionMountTests.Connect(f);
        await connected.SyncOnStarAsync("Vega");
        Assert.Equal("The star positions need this PC's location.", connected.StarGuide.Message);
        connected.ClearStarSyncs();
        connected.SlewToStar("Vega");
        Assert.Equal("The star positions need this PC's location.", connected.StarGuide.Message);

        await connected.UpdateLocationAsync();
        mount.Axes = null;
        await connected.SyncOnStarAsync(connected.StarGuide.Suggestions[0].Name);
        Assert.Equal("Could not read the mount's position. Try again.", connected.StarGuide.Message);
        Assert.Empty(connected.StarGuide.SyncedStars);
    });

    /// <summary>A star outside the altitude limits is not slewed to.</summary>
    [Fact]
    public Task AltitudeLimitsHold() => Run(async f =>
    {
        var (s, mount) = await Ready(f);
        StarSuggestion star = s.StarGuide.Suggestions[0];
        await s.SyncOnStarAsync(star.Name);
        s.SetStarAltitudes(0, 10);
        s.SlewToStar(star.Name);
        Assert.Matches($"^{star.Name} is at [0-9]+°, outside your altitude limits\\.$", s.StarGuide.Message);
        await Task.Delay(20);
        Assert.DoesNotContain("goto", mount.Calls);
    });

    /// <summary>
    /// A real telescope never swings around in daylight, when it could point near the Sun. The Sun is looked up at that
    /// moment, not taken from the last refresh.
    /// </summary>
    [Fact]
    public Task RealMountNeverSlewsWithTheSunUp() => Run(async f =>
    {
        var (s, mount) = await Ready(f);
        string star = s.StarGuide.Suggestions[0].Name;
        await s.SyncOnStarAsync(star);
        // The last refresh before the Sun reaches the limit, then almost to the next one.
        DateTimeOffset start = f.Time.GetUtcNow();
        GeoLocation here = s.StarGuide.Location!.Value;
        int refreshes = Enumerable.Range(1, 2880).First(k => SkyMath.SunPosition(start.AddSeconds(30 * (k + 1)), here).Altitude > StarGuideState.SunLimit);
        f.Time.Advance(TimeSpan.FromSeconds(30 * refreshes));
        f.Time.Advance(TimeSpan.FromSeconds(29.9));
        Assert.False(s.StarGuide.SunIsUp); // what the screen still says
        Assert.True(SkyMath.SunPosition(f.Time.GetUtcNow(), here).Altitude > StarGuideState.SunLimit);
        s.SlewToStar(star);
        Assert.Equal("Slewing is off until the Sun is well below the horizon.", s.StarGuide.Message);
        await Task.Delay(20);
        Assert.DoesNotContain("goto", mount.Calls);
    });

    /// <summary>Syncs belong to one connection: the mount may have been switched off since.</summary>
    [Fact]
    public Task ConnectingForgetsTheSyncs() => Run(async f =>
    {
        var (s, _) = await Ready(f);
        string star = s.StarGuide.Suggestions[0].Name;
        await s.SyncOnStarAsync(star);
        s.DisconnectMount();
        Assert.Empty(s.StarGuide.SyncedStars);
        await WaitFor(() => s.Mount.Connection.Kind == MountConnectionKind.Disconnected);
        s.ConnectMount();
        await WaitFor(() => s.Mount.Connection.IsConnected);
        Task late = s.SyncOnStarAsync(star); // still reading the axes when the mount goes away
        s.DisconnectMount();
        await late;
        Assert.Empty(s.StarGuide.SyncedStars);
    });

    /// <summary>A mount that comes back after a drop may have been switched off, so its syncs are gone.</summary>
    /// <param name="synced">Whether there was a sync to lose.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ADropForgetsTheSyncs(bool synced) => Run(async f =>
    {
        var (s, mount) = await Ready(f);
        string star = s.StarGuide.Suggestions[0].Name;
        if (synced) await s.SyncOnStarAsync(star);
        mount.Lost.Publish("The WiFi dropped.");
        await WaitFor(() => mount.Calls.Count(c => c == "connect") == 2 && s.Mount.Connection.IsConnected, "the reconnect");
        Assert.Empty(s.StarGuide.SyncedStars);
        Assert.Equal(synced ? "The connection to the mount was lost, so sync on a star again before slewing." : null, s.StarGuide.Message);
        s.SlewToStar(star);
        Assert.StartsWith("Sync first:", s.StarGuide.Message);
        await Task.Delay(20);
        Assert.DoesNotContain("goto", mount.Calls);
    });

    /// <summary>A Sun that cannot be placed counts as up.</summary>
    [Fact]
    public Task NoSlewWhenTheSunCannotBePlaced() => Run(async f =>
    {
        var (s, mount) = await Ready(f);
        string star = s.StarGuide.Suggestions[0].Name;
        await s.SyncOnStarAsync(star);
        f.Locate = () => Task.FromResult<(GeoLocation?, string?)>((new GeoLocation(double.NaN, 0), null));
        await s.UpdateLocationAsync();
        s.SlewToStar(star);
        Assert.Equal("Slewing is off until the Sun is well below the horizon.", s.StarGuide.Message);
        await Task.Delay(20);
        Assert.DoesNotContain("goto", mount.Calls);
    });
}
