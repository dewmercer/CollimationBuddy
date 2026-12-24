// windows/CollimationBuddy.ViewModels/SessionPreferences.cs
// Purpose:
//   The settings that belong to this PC rather than to a telescope profile, and the loading of the profiles.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <summary>Settings kept outside the telescope profiles (Swift keeps each under its own <c>UserDefaults</c> key).</summary>
public sealed record SessionPreferences
{
    /// <summary>The key the preferences are saved under.</summary>
    internal const string Key = "preferences";

    /// <summary>Backs <see cref="SimulatedCamera"/>.</summary>
    private readonly CameraSettings simulatedCamera = CameraSettings.Default;

    /// <summary>The app sets the exposure itself in Coarse mode.</summary>
    public bool AutoExposure { get; init; } = true;

    /// <summary>The simulated star is on; null until the user chooses.</summary>
    public bool? UsesSimulatedStar { get; init; }

    /// <summary>Night sky or artificial star.</summary>
    public ObservingMode ObservingMode { get; init; } = ObservingMode.Day;

    /// <summary>Play a sound when the scope becomes collimated.</summary>
    public bool SoundCues { get; init; } = true;

    /// <summary>The mount's jog speed, 1 to 9.</summary>
    public int JogRate { get; init; } = 3;

    /// <summary>How close counts as collimated.</summary>
    public CollimationTolerance Tolerance { get; init; } = CollimationTolerance.Standard;

    /// <summary>Recenter the star around screw steps when the mount is calibrated.</summary>
    public bool AutoRecenter { get; init; } = true;

    /// <summary>Measure the mount's backlash when calibrating, and make up for it when the app's own moves reverse.</summary>
    public bool CompensatesBacklash { get; init; }

    /// <summary>
    /// The simulated star's own camera settings, kept outside the profiles: a real camera's settings can leave it
    /// too dim to see, and its changes must not leak back.
    /// </summary>
    /// <exception cref="ArgumentNullException">When set to null (also by JSON null).</exception>
    public CameraSettings SimulatedCamera
    {
        get => simulatedCamera;
        init => simulatedCamera = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Only stars above this altitude (degrees, 0 to 85) are suggested.</summary>
    public double StarMinAltitude { get; init; } = StarFinder.DefaultMinAltitude;

    /// <summary>Only stars below this altitude (degrees, 5 to 90) are suggested.</summary>
    public double StarMaxAltitude { get; init; } = StarFinder.DefaultMaxAltitude;

    /// <summary>Where the telescope is, or null until found.</summary>
    public GeoLocation? Location { get; init; }

    /// <summary>Show the enlarged star over the image.</summary>
    public bool ShowStarInset { get; init; } = true;

    /// <summary>Loads the preferences, with out-of-range values corrected. Does file I/O; keep it off the UI thread.</summary>
    /// <param name="store">Where they are kept.</param>
    /// <returns>The saved preferences, or the defaults when there are none that can be read.</returns>
    public static SessionPreferences Load(IKeyValueStore store) => Load(store, out _);

    /// <summary>Loads the preferences as <see cref="Load(IKeyValueStore)"/> does, and says whether they may be saved.</summary>
    /// <param name="store">Where they are kept.</param>
    /// <param name="canSave">
    /// False when saved preferences exist but cannot be read now (locked, access denied): these are then a stand-in,
    /// and saving them would overwrite the real ones.
    /// </param>
    /// <returns>The saved preferences, or the defaults when there are none that can be read.</returns>
    public static SessionPreferences Load(IKeyValueStore store, out bool canSave)
    {
        canSave = true;
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            byte[]? data = store.Get(Key);
            if (data is null) return new SessionPreferences();
            return JsonSerializer.Deserialize<SessionPreferences>(data, SwiftJson.Options)?.InRange() ?? new SessionPreferences();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or InvalidOperationException or NotSupportedException or FormatException)
        {
            canSave = e is not (IOException or UnauthorizedAccessException); // damaged ones may be replaced
            return new SessionPreferences();
        }
    }

    /// <summary>Saves the preferences. Does file I/O; keep it off the UI thread.</summary>
    /// <param name="store">Where to keep them.</param>
    /// <returns>True when saved; false when they could not be written.</returns>
    public bool Save(IKeyValueStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            store.Set(Key, JsonSerializer.SerializeToUtf8Bytes(this, SwiftJson.Options));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Corrects values a damaged or hand-edited file could hold.</summary>
    /// <returns>Preferences with every number in its documented range.</returns>
    private SessionPreferences InRange()
    {
        bool altitudes = StarMinAltitude is >= 0 and <= 85 && StarMaxAltitude is >= 5 and <= 90 && StarMinAltitude < StarMaxAltitude;
        bool onEarth = Location is { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 };
        return this with
        {
            JogRate = Math.Clamp(JogRate, SlewRate.Min, SlewRate.Max),
            StarMinAltitude = altitudes ? StarMinAltitude : StarFinder.DefaultMinAltitude,
            StarMaxAltitude = altitudes ? StarMaxAltitude : StarFinder.DefaultMaxAltitude,
            Location = onEarth ? Location : null,
        };
    }
}

/// <summary>Loads the telescope profiles and notices when they could not be read.</summary>
public static class ProfileLoader
{
    /// <summary>The orientation of a new profile: a camera on a PC is shown as it is.</summary>
    internal static ImageOrientation DefaultOrientation => new() { Rotation = ImageRotation.None };

    /// <summary>Loads the profiles. Does file I/O; keep it off the UI thread.</summary>
    /// <param name="store">Where they are kept.</param>
    /// <returns>
    /// The profiles, and whether they may be saved. When the saved profiles exist but cannot be read now (locked,
    /// access denied), or are damaged and could not be set aside, the profiles are a stand-in, and saving them would overwrite the real ones.
    /// </returns>
    public static (ProfileStore Profiles, bool CanSave) Load(IKeyValueStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var watched = new WatchedStore(store);
        ProfileStore profiles = ProfilePersistence.Load(watched, DefaultOrientation);
        return (profiles, !watched.MustNotSave);
    }

    /// <summary>Passes calls on and remembers whether the real profiles are still in the way of a save.</summary>
    /// <param name="inner">The real store.</param>
    private sealed class WatchedStore(IKeyValueStore inner) : IKeyValueStore
    {
        /// <summary>True once a read, or setting damaged profiles aside, has failed.</summary>
        public bool MustNotSave { get; private set; }

        /// <inheritdoc/>
        public byte[]? Get(string key)
        {
            try { return inner.Get(key); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                MustNotSave = true;
                throw;
            }
        }

        /// <inheritdoc/>
        public void Set(string key, byte[] value)
        {
            try { inner.Set(key, value); }
            catch (Exception e) when (key == ProfilePersistence.UnreadableKey && e is (IOException or UnauthorizedAccessException))
            {
                MustNotSave = true;
                throw;
            }
        }
    }
}
