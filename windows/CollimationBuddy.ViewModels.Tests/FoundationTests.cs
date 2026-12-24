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
            Tolerance = CollimationTolerance.Strict, AutoRecenter = false, CompensatesBacklash = true, SimulatedCamera = new CameraSettings { Iso = 123 },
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

    /// <summary>The app starts in day mode until the user chooses night, which is then remembered.</summary>
    [Fact]
    public void StartsInDayModeUntilNightIsChosen()
    {
        var store = new MemoryStore();
        Assert.Equal(ObservingMode.Day, SessionPreferences.Load(store).ObservingMode);
        Assert.True(new SessionPreferences { ObservingMode = ObservingMode.Night }.Save(store));
        Assert.Equal(ObservingMode.Night, SessionPreferences.Load(store).ObservingMode);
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
        // Notes that a job ran. Always succeeds.
        bool Note(string what)
        {
            log.Add(what);
            return true;
        }
        saver.Enqueue("a", () => Note("a1"));
        saver.Enqueue("b", () => Note("b"));
        saver.Enqueue("a", () => Note("a2"));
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

    /// <summary>A write that fails for a moment, as while a virus scanner holds the file, is repeated at once.</summary>
    [Fact]
    public async Task SaverRepeatsAWriteThatFailedForAMoment()
    {
        int tries = 0, reports = 0;
        var saver = new BackgroundSaver { SaveFailed = () => reports++ };
        saver.Enqueue("a", () => ++tries == 3);
        Assert.True(await saver.FlushAsync());
        Assert.Equal((3, 0), (tries, reports));
    }

    /// <summary>A write that keeps failing is reported once and kept for the next save or flush.</summary>
    [Fact]
    public async Task SaverKeepsAWriteThatFailed()
    {
        bool broken = true;
        int reports = 0;
        var saved = new List<string>();
        var saver = new BackgroundSaver { SaveFailed = () => reports++ };
        // Saves, unless saving is broken. Returns whether it did.
        bool Save(string what)
        {
            if (broken) return false;
            saved.Add(what);
            return true;
        }
        saver.Enqueue("a", () => Save("a1"));
        Assert.False(await saver.FlushAsync());
        Assert.Equal(1, reports);
        saver.Enqueue("a", () => Save("a2")); // newer than the one kept
        Assert.False(await saver.FlushAsync());
        broken = false;
        Assert.True(await saver.FlushAsync());
        Assert.Equal(new[] { "a2" }, saved);
        Assert.True(await saver.FlushAsync());
        Assert.Single(saved);
    }

    /// <summary>Running out of memory in one job reaches its caller and does not end the saving.</summary>
    [Fact]
    public async Task SaverSurvivesRunningOutOfMemory()
    {
        var saver = new BackgroundSaver();
        await Assert.ThrowsAsync<OutOfMemoryException>(() =>
            saver.RunAsync<int>(() => throw new OutOfMemoryException()).WaitAsync(TimeSpan.FromSeconds(5)));
        bool first = true;
        saver.Enqueue("a", () =>
        {
            if (!first) return true;
            first = false;
            throw new OutOfMemoryException();
        });
        Assert.Equal(5, await saver.RunAsync(() => 5).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await saver.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>Damaged profiles that cannot be set aside must not be replaced later.</summary>
    [Fact]
    public void ProfilesThatCannotBeSetAsideAreNotOverwritten()
    {
        var store = new MemoryStore();
        store.Set("setupProfiles", Encoding.UTF8.GetBytes("{\"version\":99}"));
        store.FailSet = key => key == "setupProfiles.unreadable";
        Assert.False(ProfileLoader.Load(store).CanSave);
        store.FailSet = null;
        Assert.True(ProfileLoader.Load(store).CanSave);
    }
}
