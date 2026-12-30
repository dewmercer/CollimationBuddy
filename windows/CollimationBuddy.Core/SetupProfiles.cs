// windows/CollimationBuddy.Core/SetupProfiles.cs
// Purpose:
//   Telescope setup profiles and the store that holds them (port of SetupProfiles.swift): per-telescope
//   screw calibrations, image orientation, camera settings and mount calibration, and which profile is in use.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>
/// Everything that belongs to one telescope: change telescopes and all of it changes. Immutable (Swift's
/// mutable struct becomes a record; change a copy with <c>with</c>). JSON has the Swift shape.
/// </summary>
public sealed record SetupProfile
{
    /// <summary>Backing store of <see cref="Calibrations"/>: a private copy.</summary>
    private IReadOnlyList<ScrewCalibration> calibrations = Array.Empty<ScrewCalibration>();

    /// <summary>Backing store of <see cref="Name"/>; never null.</summary>
    private string name = "";

    /// <summary>Backing store of <see cref="Orientation"/>; never null.</summary>
    private ImageOrientation orientation = new();

    /// <summary>Backing store of <see cref="CameraSettings"/>; never null.</summary>
    private CameraSettings cameraSettings = CameraSettings.Default;

    /// <summary>
    /// Creates a profile. The parameter order differs from Swift (the id is last, because C# optional
    /// parameters cannot precede the required name).
    /// </summary>
    /// <param name="name">The profile name, as the user sees it.</param>
    /// <param name="calibrations">Screw calibrations, one per analysis mode; copied. Default none.</param>
    /// <param name="orientation">The image orientation. Default <c>new ImageOrientation()</c> (Swift's default).</param>
    /// <param name="cameraSettings">Real-camera settings. Default <see cref="CameraSettings.Default"/>.</param>
    /// <param name="mountCalibration">The mount calibration, or null.</param>
    /// <param name="id">The id. Default a new random UUID.</param>
    /// <param name="screwPlacement">Where the screws are on the picture, or null when not shown yet.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="name"/> is null.</exception>
    public SetupProfile(string name, IEnumerable<ScrewCalibration>? calibrations = null, ImageOrientation? orientation = null,
        CameraSettings? cameraSettings = null, MountCalibration? mountCalibration = null, Guid? id = null,
        ScrewPlacement? screwPlacement = null)
    {
        Id = id ?? Guid.NewGuid();
        Name = name;
        Calibrations = calibrations?.ToList() ?? new List<ScrewCalibration>();
        Orientation = orientation ?? new ImageOrientation();
        CameraSettings = cameraSettings ?? CameraSettings.Default;
        MountCalibration = mountCalibration;
        ScrewPlacement = screwPlacement;
    }

    /// <summary>Used by the JSON reader, which then sets every property (so a missing key can be rejected, as Swift does).</summary>
    [JsonConstructor]
    private SetupProfile() { }

    /// <summary>The profile's identity.</summary>
    [JsonRequired]
    public Guid Id { get; init; }

    /// <summary>The profile name.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has a null name).</exception>
    [JsonRequired]
    public string Name
    {
        get => name;
        init => name = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Screw calibrations, one per analysis mode. Copied on set; read-only.</summary>
    [JsonRequired]
    public IReadOnlyList<ScrewCalibration> Calibrations
    {
        get => calibrations;
        init
        {
            var copy = (value ?? throw new ArgumentNullException(nameof(value))).ToList();
            if (copy.Any(c => c is null)) throw new ArgumentException("A calibration is null.", nameof(value));
            calibrations = copy.AsReadOnly();
        }
    }

    /// <summary>How frames are turned and mirrored.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has a null orientation).</exception>
    [JsonRequired]
    public ImageOrientation Orientation
    {
        get => orientation;
        init => orientation = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Real-camera settings (the simulated star keeps its own, outside profiles).</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null camera settings).</exception>
    [JsonRequired]
    public CameraSettings CameraSettings
    {
        get => cameraSettings;
        init => cameraSettings = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The mount calibration, or null.</summary>
    public MountCalibration? MountCalibration { get; init; }

    /// <summary>Where the screws are on the picture, or null until the user has shown it (omitted from JSON).</summary>
    public ScrewPlacement? ScrewPlacement { get; init; }

    /// <summary>Value equality that compares the calibrations by content, as Swift's array equality does.</summary>
    /// <param name="other">The other profile.</param>
    /// <returns>True when every field is equal.</returns>
    public bool Equals(SetupProfile? other) =>
        other is not null && Id == other.Id && Name == other.Name && Calibrations.SequenceEqual(other.Calibrations)
        && Orientation == other.Orientation && CameraSettings == other.CameraSettings && Equals(MountCalibration, other.MountCalibration)
        && ScrewPlacement == other.ScrewPlacement;

    /// <summary>Hash consistent with <see cref="Equals(SetupProfile?)"/>.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() => HashCode.Combine(Id, Name, Calibrations.Count, Orientation, CameraSettings);
}

/// <summary>What a remote needs to list profiles.</summary>
/// <param name="Id">The profile id.</param>
/// <param name="Name">The profile name.</param>
public sealed record ProfileSummary(Guid Id, string Name);

/// <summary>Why a profile operation was refused (Swift's <c>ProfileError</c>).</summary>
public enum ProfileError
{
    /// <summary>The name is empty after trimming.</summary>
    EmptyName,

    /// <summary>Another profile already has the name (ignoring case).</summary>
    DuplicateName,

    /// <summary>The last remaining profile cannot be deleted.</summary>
    LastProfile,
}

/// <summary>Messages for <see cref="ProfileError"/> (Swift's <c>errorDescription</c>).</summary>
public static class ProfileErrorExtensions
{
    /// <summary>The message to show the user.</summary>
    /// <param name="error">The error.</param>
    /// <returns>The user-facing text.</returns>
    public static string Description(this ProfileError error) => error switch
    {
        ProfileError.EmptyName => "Enter a name for the profile.",
        ProfileError.DuplicateName => "A profile with that name already exists.",
        ProfileError.LastProfile => "The last profile can't be deleted.",
        _ => error.ToString(),
    };
}

/// <summary>The exception carrying a <see cref="ProfileError"/> (C# has no throwing enums).</summary>
public sealed class ProfileException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="error">What was refused.</param>
    public ProfileException(ProfileError error) : base(error.Description()) => Error = error;

    /// <summary>What was refused.</summary>
    public ProfileError Error { get; }
}

/// <summary>
/// The telescope profiles and which one is in use. There is always at least one. A mutable class
/// standing in for Swift's struct: use <see cref="Clone"/> where Swift would copy.
/// </summary>
[JsonConverter(typeof(ProfileStoreJsonConverter))]
public sealed class ProfileStore : IEquatable<ProfileStore>
{
    /// <summary>The profiles, in order.</summary>
    private readonly List<SetupProfile> profiles;

    /// <summary>Creates a store with one profile, which is active.</summary>
    /// <param name="first">The first profile.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="first"/> is null.</exception>
    public ProfileStore(SetupProfile first)
    {
        profiles = new List<SetupProfile> { first ?? throw new ArgumentNullException(nameof(first)) };
        ActiveID = first.Id;
    }

    /// <summary>Used by the JSON reader (already validated).</summary>
    /// <param name="profiles">At least one profile.</param>
    /// <param name="activeID">The active profile's id; when it matches none, the first profile becomes active.</param>
    internal ProfileStore(IEnumerable<SetupProfile> profiles, Guid activeID)
    {
        this.profiles = WithOwnIds(profiles);
        ActiveID = this.profiles.Any(p => p.Id == activeID) ? activeID : this.profiles[0].Id;
    }

    /// <summary>Gives profiles that repeat an earlier one's id their own: selecting and deleting go by id.</summary>
    /// <param name="profiles">The profiles as read; ids repeat only in a damaged or hand-edited file.</param>
    /// <returns>The same profiles, each with a different id.</returns>
    private static List<SetupProfile> WithOwnIds(IEnumerable<SetupProfile> profiles)
    {
        var seen = new HashSet<Guid>();
        return profiles.Select(p => seen.Add(p.Id) ? p : p with { Id = Guid.NewGuid() }).ToList();
    }

    /// <summary>The profiles that can still be read from a damaged store.</summary>
    /// <param name="json">The JSON of a store.</param>
    /// <returns>A store with the undamaged profiles, or null when there are none.</returns>
    internal static ProfileStore? Salvaged(byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("profiles", out JsonElement saved) || saved.ValueKind != JsonValueKind.Array) return null;
            var good = saved.EnumerateArray().Select(TryRead<SetupProfile>).OfType<SetupProfile>().ToList();
            if (good.Count == 0) return null;
            Guid active = document.RootElement.TryGetProperty("activeID", out JsonElement id) ? TryRead<Guid>(id) : default;
            return new ProfileStore(good, active);
        }
        catch (JsonException) { return null; }

        // Reads a value; the default value when it is damaged.
        static T? TryRead<T>(JsonElement element)
        {
            try { return element.Deserialize<T>(SwiftJson.Options); }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException) { return default; }
        }
    }

    /// <summary>The profiles, in order (a snapshot).</summary>
    public IReadOnlyList<SetupProfile> Profiles => profiles.ToArray();

    /// <summary>The id of the profile in use.</summary>
    public Guid ActiveID { get; private set; }

    /// <summary>
    /// The profile in use, or the first when the active id matches none. Setting replaces the active profile
    /// (keeping its id); it does nothing when the active id matches none.
    /// </summary>
    public SetupProfile Active
    {
        get => profiles.FirstOrDefault(p => p.Id == ActiveID) ?? profiles[0];
        set
        {
            int i = profiles.FindIndex(p => p.Id == ActiveID);
            if (i < 0) return;
            profiles[i] = (value ?? throw new ArgumentNullException(nameof(value))) with { Id = ActiveID };
        }
    }

    /// <summary>A summary per profile.</summary>
    public IReadOnlyList<ProfileSummary> Summaries => profiles.Select(p => new ProfileSummary(p.Id, p.Name)).ToList();

    /// <summary>
    /// Adds a fresh (uncalibrated) profile and makes it active. <paramref name="orientation"/> is the platform's
    /// default, as in <see cref="ProfilePersistence.Load"/>.
    /// </summary>
    /// <param name="name">The name; trimmed.</param>
    /// <param name="orientation">The new profile's orientation. Default <c>new ImageOrientation()</c> (Swift's default); the Windows app passes an unrotated one.</param>
    /// <returns>The new profile.</returns>
    /// <exception cref="ProfileException"><see cref="ProfileError.EmptyName"/> when the trimmed name is empty; <see cref="ProfileError.DuplicateName"/> when a profile has it already (ignoring case).</exception>
    public SetupProfile Create(string name, ImageOrientation? orientation = null)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) throw new ProfileException(ProfileError.EmptyName);
        if (profiles.Any(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            throw new ProfileException(ProfileError.DuplicateName);
        var profile = new SetupProfile(trimmed, orientation: orientation);
        profiles.Add(profile);
        ActiveID = profile.Id;
        return profile;
    }

    /// <summary>Makes a profile active; ignores an unknown id.</summary>
    /// <param name="id">The profile id.</param>
    public void Select(Guid id)
    {
        if (profiles.Any(p => p.Id == id)) ActiveID = id;
    }

    /// <summary>Deletes a profile. Deleting the active profile makes the first remaining one active.</summary>
    /// <param name="id">The profile id; an unknown id deletes nothing.</param>
    /// <exception cref="ProfileException"><see cref="ProfileError.LastProfile"/> when only one profile is left.</exception>
    public void Delete(Guid id)
    {
        if (profiles.Count <= 1) throw new ProfileException(ProfileError.LastProfile);
        profiles.RemoveAll(p => p.Id == id);
        if (id == ActiveID) ActiveID = profiles[0].Id;
    }

    /// <summary>A copy that shares nothing with this store (profiles are immutable, so a list copy is enough).</summary>
    /// <returns>The copy.</returns>
    public ProfileStore Clone() => new(profiles, ActiveID);

    /// <summary>Value equality: same profiles in order and the same active id.</summary>
    /// <param name="other">The other store.</param>
    /// <returns>True when equal.</returns>
    public bool Equals(ProfileStore? other) => other is not null && ActiveID == other.ActiveID && profiles.SequenceEqual(other.profiles);

    /// <summary>Value equality.</summary>
    /// <param name="obj">The other object.</param>
    /// <returns>True when it is an equal store.</returns>
    public override bool Equals(object? obj) => Equals(obj as ProfileStore);

    /// <summary>Hash consistent with <see cref="Equals(ProfileStore?)"/>.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() => HashCode.Combine(ActiveID, profiles.Count);
}

/// <summary>Reads and writes a <see cref="ProfileStore"/> as <c>{"profiles": [...], "activeID": "..."}</c>.</summary>
public sealed class ProfileStoreJsonConverter : JsonConverter<ProfileStore>
{
    /// <summary>The JSON shape.</summary>
    private sealed class Dto
    {
        /// <summary>The profiles.</summary>
        [JsonRequired]
        public List<SetupProfile> Profiles { get; set; } = new();

        /// <summary>The active profile's id.</summary>
        [JsonRequired]
        [JsonPropertyName("activeID")]
        public Guid ActiveID { get; set; }
    }

    /// <summary>Reads a store; keys it does not know are ignored.</summary>
    /// <param name="reader">The reader, at the start of the object.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Serializer options.</param>
    /// <returns>The store.</returns>
    /// <exception cref="JsonException">When the JSON is not a store, a required key is missing, or there are no profiles (Swift would accept that and then crash on use).</exception>
    public override ProfileStore Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var dto = JsonSerializer.Deserialize<Dto>(ref reader, options) ?? throw new JsonException("A profile store must be an object.");
        if (dto.Profiles.Count == 0 || dto.Profiles.Any(p => p is null)) throw new JsonException("A profile store needs at least one profile.");
        return new ProfileStore(dto.Profiles, dto.ActiveID);
    }

    /// <summary>Writes a store.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The store.</param>
    /// <param name="options">Serializer options.</param>
    public override void Write(Utf8JsonWriter writer, ProfileStore value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, new Dto { Profiles = value.Profiles.ToList(), ActiveID = value.ActiveID }, options);
}
