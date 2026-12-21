// windows/CollimationBuddy.ViewModels.Tests/FoundationTests.cs
// Purpose:
//   Tests of the UI context, the saved preferences, the profile loader and the background saver.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of what the session is built on.</summary>
public class FoundationTests
{
    /// <summary>Awaits and scheduler work come back to the one UI thread, and other threads are refused.</summary>
    [Fact]
    public Task ContinuationsStayOnTheUiThread() => UiThread.RunAsync(async ui =>
    {
        int id = Environment.CurrentManagedThreadId;
        await Task.Run(() => Assert.False(ui.IsCurrent));
        Assert.Equal(id, Environment.CurrentManagedThreadId);
        Assert.True(ui.IsCurrent);
        ui.VerifyAccess();
        int scheduled = await Task.Factory.StartNew(() => Environment.CurrentManagedThreadId,
            CancellationToken.None, TaskCreationOptions.None, ui.Scheduler);
        Assert.Equal(id, scheduled);
        var posted = new TaskCompletionSource<int>();
        await Task.Run(() => ui.Post(() => posted.SetResult(Environment.CurrentManagedThreadId)));
        Assert.Equal(id, await posted.Task);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(ui.VerifyAccess));
    });

    /// <summary>What is saved is loaded again.</summary>
    [Fact]
    public void PreferencesRoundTrip()
    {
        var store = new MemoryStore();
        var saved = new SessionPreferences
        {
            AutoExposure = false, UsesSimulatedStar = true, ObservingMode = ObservingMode.Day, SoundCues = false, JogRate = 7,
            Tolerance = CollimationTolerance.Strict, AutoRecenter = false, SimulatedCamera = new CameraSettings { Iso = 123 },
            StarMinAltitude = 30, StarMaxAltitude = 60, Location = new GeoLocation(51.5, -0.1), ShowStarInset = false,
        };
        Assert.True(saved.Save(store));
        Assert.Equal(saved, SessionPreferences.Load(store));
    }

    /// <summary>Nothing saved, or nothing usable, gives the defaults.</summary>
    /// <param name="json">The saved text, or null for never saved.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"jogRate\":")]
    [InlineData("[1,2]")]
    [InlineData("{\"simulatedCamera\":null}")]
    public void UnusablePreferencesGiveDefaults(string? json)
    {
        var store = new MemoryStore();
        if (json is not null) store.Set(SessionPreferences.Key, Encoding.UTF8.GetBytes(json));
        Assert.Equal(new SessionPreferences(), SessionPreferences.Load(store));
    }

    /// <summary>A locked store gives defaults instead of throwing.</summary>
    [Fact]
    public void LockedPreferencesGiveDefaults() =>
        Assert.Equal(new SessionPreferences(), SessionPreferences.Load(new MemoryStore { Locked = true }));

    /// <summary>Out-of-range values are brought back into range.</summary>
    /// <param name="json">The saved text.</param>
    /// <param name="rate">The expected jog rate.</param>
    /// <param name="min">The expected lowest altitude.</param>
    /// <param name="max">The expected highest altitude.</param>
    [Theory]
    [InlineData("{\"jogRate\":99}", 9, 20, 70)]
    [InlineData("{\"jogRate\":-4}", 1, 20, 70)]
    [InlineData("{\"starMinAltitude\":60,\"starMaxAltitude\":30}", 3, 20, 70)]
    [InlineData("{\"starMinAltitude\":1e999}", 3, 20, 70)]
    [InlineData("{\"starMinAltitude\":-50,\"starMaxAltitude\":60}", 3, 20, 70)]
    [InlineData("{\"starMinAltitude\":40,\"starMaxAltitude\":60}", 3, 40, 60)]
    public void PreferencesAreBroughtIntoRange(string json, int rate, double min, double max)
    {
        var store = new MemoryStore();
        store.Set(SessionPreferences.Key, Encoding.UTF8.GetBytes(json));
        var p = SessionPreferences.Load(store);
        Assert.Equal((rate, min, max), (p.JogRate, p.StarMinAltitude, p.StarMaxAltitude));
    }

    /// <summary>A location that cannot be on Earth is forgotten.</summary>
    [Fact]
    public void ImpossibleLocationIsForgotten()
    {
        var store = new MemoryStore();
        store.Set(SessionPreferences.Key, Encoding.UTF8.GetBytes("{\"location\":{\"latitude\":1e999,\"longitude\":0}}"));
        Assert.Null(SessionPreferences.Load(store).Location);
    }

    /// <summary>The first profile keeps the image as the camera gives it, and can be saved.</summary>
    [Fact]
    public void FirstProfileIsUnrotated()
    {
        var (profiles, canSave) = ProfileLoader.Load(new MemoryStore());
        Assert.True(canSave);
        Assert.Equal(ImageRotation.None, profiles.Active.Orientation.Rotation);
    }

    /// <summary>When the profiles cannot be read now, the stand-in must not replace them later.</summary>
    [Fact]
    public void LockedProfilesAreNotOverwritten()
    {
        var store = new MemoryStore();
        ProfileLoader.Load(store);
        var real = store.Values.ToArray();
        store.Locked = true;
        Assert.False(ProfileLoader.Load(store).CanSave);
        Assert.Equal(real, store.Values.ToArray());
    }

    /// <summary>Work runs in order, one at a time, off the calling thread; a waiting write is replaced by a newer one.</summary>
    [Fact]
    public async Task SaverKeepsOrderAndCoalesces()
    {
        var saver = new BackgroundSaver();
        var log = new List<string>();
        using var gate = new ManualResetEventSlim();
        Task<int> first = saver.RunAsync(() => { gate.Wait(); log.Add("first"); return Environment.CurrentManagedThreadId; });
        saver.Enqueue("a", () => log.Add("a1"));
        saver.Enqueue("b", () => log.Add("b"));
        saver.Enqueue("a", () => log.Add("a2"));
        gate.Set();
        await saver.FlushAsync();
        Assert.True(first.IsCompletedSuccessfully);
        Assert.Equal(new[] { "first", "a2", "b" }, log);
    }

    /// <summary>A failing write does not stop the ones after it, and a failing read reports to its caller.</summary>
    [Fact]
    public async Task SaverSurvivesFailures()
    {
        var saver = new BackgroundSaver();
        saver.Enqueue("bad", () => throw new IOException("disk full"));
        await Assert.ThrowsAsync<IOException>(() => saver.RunAsync<int>(() => throw new IOException("gone")));
        Assert.Equal(5, await saver.RunAsync(() => 5));
        await saver.FlushAsync();
        Assert.Equal(6, await saver.RunAsync(() => 6)); // works again after going idle
    }
}
