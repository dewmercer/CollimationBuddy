// windows/CollimationBuddy.Core.Tests/ProfileTests.cs
// Purpose:
//   Tests for SetupProfiles.cs and ProfilePersistence.cs: the profile store rules (ported from
//   SetupProfileTests.swift and ProfilePersistenceTests.swift without the legacy migration), the
//   key-value stores, and loading corrupt, empty or odd saved data.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>An in-memory key-value store for tests.</summary>
internal sealed class MemoryKeyValueStore : IKeyValueStore
{
    /// <summary>The saved values by key.</summary>
    public Dictionary<string, byte[]> Values { get; } = new();

    /// <summary>Returns a saved value.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The bytes, or null when the key was never set.</returns>
    public byte[]? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;

    /// <summary>Saves a value.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The bytes.</param>
    public void Set(string key, byte[] value) => Values[key] = value;
}

/// <summary>Tests for the profile store, its persistence and the file key-value store.</summary>
public class ProfileTests
{
    /// <summary>The calibration used by the Swift tests, with a fixed date (a "now" date has tick precision a JSON double cannot keep).</summary>
    private static readonly ScrewCalibration Calibration = new(AnalysisMode.Coarse,
        new Dictionary<ScrewID, Point2> { [ScrewID.A] = new(1, 0), [ScrewID.B] = new(0, 2), [ScrewID.C] = new(-1, -1) },
        new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

    /// <summary>A store with one calibrated, turned profile.</summary>
    /// <returns>The store.</returns>
    private static ProfileStore MakeStore() =>
        new(new SetupProfile("My Telescope", new[] { Calibration }, new ImageOrientation { Rotation = ImageRotation.UpsideDown }));

    /// <summary>A fresh temporary directory path (not yet created).</summary>
    /// <returns>The path.</returns>
    private static string TempDir() => Path.Combine(Path.GetTempPath(), "cb-profile-" + Guid.NewGuid());

    /// <summary>Create trims the name, starts fresh and becomes active.</summary>
    [Fact]
    public void Create_TrimsNameStartsFreshAndBecomesActive()
    {
        var store = MakeStore();
        var created = store.Create("  Edge HD  ");
        Assert.Equal(created.Id, store.ActiveID);
        Assert.Equal("Edge HD", store.Active.Name);
        Assert.Empty(store.Active.Calibrations);
        Assert.Equal(new ImageOrientation(), store.Active.Orientation);
        Assert.Equal(CameraSettings.Default, store.Active.CameraSettings);
        Assert.Null(store.Active.MountCalibration);
        Assert.Equal(2, store.Profiles.Count);
    }

    /// <summary>Create uses the given default orientation, as Load does.</summary>
    [Fact]
    public void Create_UsesGivenDefaultOrientation()
    {
        var store = MakeStore();
        var unrotated = new ImageOrientation { Rotation = ImageRotation.None };
        var created = store.Create("ZWO", unrotated);
        Assert.Equal(unrotated, created.Orientation);
        Assert.Equal(unrotated, store.Active.Orientation);
        Assert.Equal(unrotated, ProfilePersistence.Load(new MemoryKeyValueStore(), unrotated).Active.Orientation);
    }

    /// <summary>Empty and duplicate names are refused and change nothing.</summary>
    [Fact]
    public void Create_RejectsEmptyAndDuplicateNames()
    {
        var store = MakeStore();
        Assert.Equal(ProfileError.EmptyName, Assert.Throws<ProfileException>(() => store.Create("   ")).Error);
        Assert.Equal(ProfileError.DuplicateName, Assert.Throws<ProfileException>(() => store.Create(" my telescope")).Error);
        Assert.Single(store.Profiles);
    }

    /// <summary>The error messages are the Swift ones.</summary>
    [Fact]
    public void ProfileError_HasSwiftDescriptions()
    {
        Assert.Equal("Enter a name for the profile.", ProfileError.EmptyName.Description());
        Assert.Equal("A profile with that name already exists.", ProfileError.DuplicateName.Description());
        Assert.Equal("The last profile can't be deleted.", ProfileError.LastProfile.Description());
        Assert.Equal("The last profile can't be deleted.", new ProfileException(ProfileError.LastProfile).Message);
    }

    /// <summary>Select switches and ignores unknown ids.</summary>
    [Fact]
    public void Select_SwitchesAndIgnoresUnknownIds()
    {
        var store = MakeStore();
        var a = store.ActiveID;
        store.Create("B");
        store.Select(a);
        Assert.Equal(a, store.ActiveID);
        store.Select(Guid.NewGuid());
        Assert.Equal(a, store.ActiveID);
    }

    /// <summary>Deleting the active profile makes the first remaining one active.</summary>
    [Fact]
    public void Delete_ActiveFallsBackToFirstRemaining()
    {
        var store = MakeStore();
        var a = store.ActiveID;
        var b = store.Create("B");
        var c = store.Create("C");
        store.Delete(c.Id);
        Assert.Equal(a, store.ActiveID);
        Assert.Equal(2, store.Profiles.Count);
        store.Select(a);
        store.Delete(b.Id);
        Assert.Equal(a, store.ActiveID);
        Assert.Equal(new[] { new ProfileSummary(a, "My Telescope") }, store.Summaries);
    }

    /// <summary>The last profile cannot be deleted.</summary>
    [Fact]
    public void Delete_LastProfileIsRefused()
    {
        var store = MakeStore();
        Assert.Equal(ProfileError.LastProfile, Assert.Throws<ProfileException>(() => store.Delete(store.ActiveID)).Error);
        Assert.Single(store.Profiles);
    }

    /// <summary>The Active setter writes back to the active profile only and keeps its id.</summary>
    [Fact]
    public void Active_SetterWritesBack()
    {
        var store = MakeStore();
        var a = store.ActiveID;
        store.Create("B");
        store.Active = store.Active with { Orientation = store.Active.Orientation with { FlipVertical = true } };
        Assert.True(store.Profiles.First(p => p.Id == store.ActiveID).Orientation.FlipVertical);
        Assert.False(store.Profiles.First(p => p.Id == a).Orientation.FlipVertical);
        store.Active = store.Active with { Id = Guid.NewGuid() };
        Assert.Equal(store.ActiveID, store.Active.Id);
    }

    /// <summary>A clone does not share state with the original (Swift structs copy).</summary>
    [Fact]
    public void Clone_IsIndependent()
    {
        var store = MakeStore();
        var copy = store.Clone();
        copy.Create("B");
        Assert.Single(store.Profiles);
        Assert.Equal(2, copy.Profiles.Count);
        Assert.Equal(store, store.Clone());
    }

    /// <summary>A store round-trips through JSON.</summary>
    [Fact]
    public void Json_RoundTrips()
    {
        var store = MakeStore();
        store.Create("B");
        var back = JsonSerializer.Deserialize<ProfileStore>(JsonSerializer.Serialize(store, SwiftJson.Options), SwiftJson.Options);
        Assert.Equal(store, back);
    }

    /// <summary>Profiles that share an id in a damaged file get their own when read, so deleting one leaves the others.</summary>
    [Fact]
    public void Json_GivesProfilesWithTheSameIdTheirOwn()
    {
        var a = new SetupProfile("A");
        SetupProfile[] saved = { a, a with { Name = "B" }, new("C"), a with { Name = "D" } };
        string json = JsonSerializer.Serialize(new { profiles = saved, activeID = a.Id }, SwiftJson.Options);
        var store = JsonSerializer.Deserialize<ProfileStore>(json, SwiftJson.Options)!;
        Assert.Equal(new[] { "A", "B", "C", "D" }, store.Profiles.Select(p => p.Name));
        Assert.Equal(4, store.Profiles.Select(p => p.Id).Distinct().Count());
        Assert.Equal(a, store.Active);
        Assert.Equal(saved[2], store.Profiles[2]);
        store.Delete(a.Id);
        Assert.Equal(new[] { "B", "C", "D" }, store.Profiles.Select(p => p.Name));
        Assert.Equal("B", store.Active.Name);
    }

    /// <summary>JSON that Swift's JSONEncoder wrote (checked against a real run) reads in C#.</summary>
    [Fact]
    public void Json_ReadsSwiftOutput()
    {
        // Saved profiles as Swift writes them.
        const string swift = "{\"profiles\":[{\"cameraSettings\":{\"lens\":\"wide\",\"iso\":400,\"zoom\":1,\"exposureDuration\":0.03333333333333333,\"lensPosition\":1},"
            + "\"mountCalibration\":{\"zoom\":1,\"responses\":[\"azimuth\",{\"y\":0,\"x\":5},\"altitude\",{\"y\":-5,\"x\":0}],\"lens\":\"wide\",\"date\":800000000.25,\"rate\":3},"
            + "\"calibrations\":[{\"responses\":[\"a\",{\"y\":0,\"x\":1},\"b\",{\"x\":0,\"y\":2},\"c\",{\"y\":-1,\"x\":-1}],\"mode\":\"coarse\",\"date\":800000000.25}],"
            + "\"id\":\"11111111-2222-3333-4444-555555555555\",\"name\":\"My Telescope\","
            + "\"orientation\":{\"rotation\":180,\"flipHorizontal\":true,\"flipVertical\":false}}],\"activeID\":\"11111111-2222-3333-4444-555555555555\"}";
        var store = JsonSerializer.Deserialize<ProfileStore>(swift, SwiftJson.Options)!;
        var p = store.Active;
        Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), p.Id);
        Assert.Equal("My Telescope", p.Name);
        Assert.Equal(new ImageOrientation { Rotation = ImageRotation.UpsideDown, FlipHorizontal = true }, p.Orientation);
        Assert.Equal(Calibration with { Date = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(800000000.25) }, Assert.Single(p.Calibrations));
        Assert.Equal(3, p.MountCalibration!.Rate);
        Assert.Equal(CameraSettings.Default, p.CameraSettings);
        Assert.Equal("\"11111111-2222-3333-4444-555555555555\"", JsonSerializer.Serialize(p.Id, SwiftJson.Options).ToLowerInvariant());
        Assert.Contains("\"activeID\":\"11111111-2222-3333-4444-555555555555\"", JsonSerializer.Serialize(store, SwiftJson.Options));
    }

    /// <summary>A fresh install gets the default profile, saved for next time.</summary>
    [Fact]
    public void Load_FreshInstall_GetsDefaultProfileAndSavesIt()
    {
        var kv = new MemoryKeyValueStore();
        var p = ProfilePersistence.Load(kv).Active;
        Assert.Equal("My Telescope", p.Name);
        Assert.Equal(ProfilePersistence.FirstProfileName, p.Name);
        Assert.Equal(new ImageOrientation { Rotation = ImageRotationExtensions.Default }, p.Orientation);
        Assert.Empty(p.Calibrations);
        Assert.Null(p.MountCalibration);
        Assert.Equal(CameraSettings.Default, p.CameraSettings);
        Assert.NotNull(kv.Get("setupProfiles"));
    }

    /// <summary>A fresh install uses the given default orientation and keeps it on the next load.</summary>
    [Fact]
    public void Load_FreshInstall_UsesGivenDefaultOrientation()
    {
        var kv = new MemoryKeyValueStore();
        var none = new ImageOrientation { Rotation = ImageRotation.None };
        Assert.Equal(none, ProfilePersistence.Load(kv, none).Active.Orientation);
        Assert.Equal(none, ProfilePersistence.Load(kv).Active.Orientation);
    }

    /// <summary>A saved store loads unchanged.</summary>
    [Fact]
    public void Load_SavedStore_IsUnchanged()
    {
        var kv = new MemoryKeyValueStore();
        var store = new ProfileStore(new SetupProfile("A"));
        store.Create("B");
        ProfilePersistence.Save(store, kv);
        Assert.Equal(store, ProfilePersistence.Load(kv));
    }

    /// <summary>Corrupt bytes give a default store (replacing the corrupt value), never an exception.</summary>
    [Fact]
    public void Load_CorruptBytes_ReturnsDefaultStore()
    {
        foreach (var junk in new[] { "not json", "{\"profiles\":[{\"id\":", "[1,2,3]", "{\"profiles\":[],\"activeID\":\"11111111-2222-3333-4444-555555555555\"}",
                     "{\"profiles\":[{\"name\":\"x\"}],\"activeID\":\"nope\"}", "null" })
        {
            var kv = new MemoryKeyValueStore();
            kv.Set("setupProfiles", Encoding.UTF8.GetBytes(junk));
            var store = ProfilePersistence.Load(kv);
            Assert.Single(store.Profiles);
            Assert.Equal("My Telescope", store.Active.Name);
            // The corrupt value was replaced by a loadable one.
            Assert.Equal(store, ProfilePersistence.Load(kv));
        }
        var binary = new MemoryKeyValueStore();
        binary.Set("setupProfiles", new byte[] { 0xFF, 0xFE, 0x00, 0x80 });
        Assert.Single(ProfilePersistence.Load(binary).Profiles);
    }

    /// <summary>Empty saved bytes give a default store.</summary>
    [Fact]
    public void Load_Empty_ReturnsDefaultStore()
    {
        var kv = new MemoryKeyValueStore();
        kv.Set("setupProfiles", Array.Empty<byte>());
        var store = ProfilePersistence.Load(kv);
        Assert.Equal("My Telescope", store.Active.Name);
        Assert.Single(store.Profiles);
    }

    /// <summary>Keys this version does not know are ignored, as Swift's decoder ignores them.</summary>
    [Fact]
    public void Load_UnknownExtraKeys_Ignored()
    {
        var store = new ProfileStore(new SetupProfile("Scope"));
        var json = JsonSerializer.Serialize(store, SwiftJson.Options)
            .Replace("\"name\":\"Scope\"", "\"name\":\"Scope\",\"futureThing\":{\"a\":[1,2]}")
            .Replace("{\"profiles\"", "{\"newerVersion\":7,\"profiles\"");
        var kv = new MemoryKeyValueStore();
        kv.Set("setupProfiles", Encoding.UTF8.GetBytes(json));
        Assert.Equal(store, ProfilePersistence.Load(kv));
    }

    /// <summary>An active id that matches no profile falls back to the first profile, as in Swift.</summary>
    [Fact]
    public void Active_UnknownActiveId_FallsBackToFirst()
    {
        var json = "{\"profiles\":[{\"id\":\"11111111-2222-3333-4444-555555555555\",\"name\":\"A\",\"calibrations\":[],"
            + "\"orientation\":{\"rotation\":90,\"flipHorizontal\":false,\"flipVertical\":false},\"cameraSettings\":{\"lens\":\"wide\",\"iso\":400,\"zoom\":1,"
            + "\"exposureDuration\":0.03,\"lensPosition\":1}}],\"activeID\":\"99999999-2222-3333-4444-555555555555\"}";
        var kv = new MemoryKeyValueStore();
        kv.Set("setupProfiles", Encoding.UTF8.GetBytes(json));
        Assert.Equal("A", ProfilePersistence.Load(kv).Active.Name);
    }

    /// <summary>The file store reads back what it wrote, one file per key, and survives awkward keys.</summary>
    [Fact]
    public void FileKeyValueStore_RoundTripsAndEscapesKeys()
    {
        var dir = TempDir();
        var kv = new FileKeyValueStore(dir);
        Assert.Null(kv.Get("missing"));
        kv.Set("setupProfiles", new byte[] { 1, 2, 3 });
        kv.Set("a/b:c*?\\..", new byte[] { 9 });
        kv.Set("CON", new byte[] { 7 });
        Assert.Equal(new byte[] { 1, 2, 3 }, new FileKeyValueStore(dir).Get("setupProfiles"));
        Assert.Equal(new byte[] { 9 }, kv.Get("a/b:c*?\\.."));
        Assert.Equal(new byte[] { 7 }, kv.Get("CON"));
        kv.Set("setupProfiles", new byte[] { 4 });
        Assert.Equal(new byte[] { 4 }, kv.Get("setupProfiles"));
        Assert.Equal(3, Directory.GetFiles(dir).Length);
        Assert.DoesNotContain(Directory.GetFiles(dir), f => f.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.All(Directory.GetFiles(dir), f => Assert.Equal(dir, Path.GetDirectoryName(f)));
    }

    /// <summary>An empty key is refused.</summary>
    [Fact]
    public void FileKeyValueStore_EmptyKey_Throws()
    {
        var kv = new FileKeyValueStore(TempDir());
        Assert.Throws<ArgumentException>(() => kv.Set("", new byte[1]));
        Assert.Throws<ArgumentException>(() => kv.Get(""));
    }

    /// <summary>Profiles saved through the file store load back after "restarting".</summary>
    [Fact]
    public void Load_ThroughFileStore_PersistsAcrossInstances()
    {
        var dir = TempDir();
        var store = ProfilePersistence.Load(new FileKeyValueStore(dir));
        store.Create("Second");
        ProfilePersistence.Save(store, new FileKeyValueStore(dir));
        Assert.Equal(store, ProfilePersistence.Load(new FileKeyValueStore(dir)));
    }

    /// <summary>Profile store JSON with one field of the first profile set to JSON null.</summary>
    /// <param name="field">The profile field.</param>
    /// <returns>The JSON text.</returns>
    private static string StoreJsonWithNull(string field)
    {
        var store = MakeStore();
        var node = JsonNode.Parse(JsonSerializer.Serialize(store, SwiftJson.Options))!;
        node["profiles"]![0]![field] = null;
        return node.ToJsonString();
    }

    /// <summary>A JSON null in a required, non-optional profile field is rejected, as Swift rejects it.</summary>
    /// <param name="field">The field set to null.</param>
    [Theory]
    [InlineData("orientation")]
    [InlineData("name")]
    [InlineData("cameraSettings")]
    [InlineData("calibrations")]
    public void Json_NullRequiredField_IsRejected(string field)
    {
        var json = StoreJsonWithNull(field);
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<ProfileStore>(json, SwiftJson.Options));
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<SetupProfile>(
            JsonNode.Parse(json)!["profiles"]![0]!.ToJsonString(), SwiftJson.Options));
        var kv = new MemoryKeyValueStore();
        kv.Set("setupProfiles", Encoding.UTF8.GetBytes(json));
        var loaded = ProfilePersistence.Load(kv);
        Assert.Equal("My Telescope", loaded.Active.Name);
        Assert.Equal(Encoding.UTF8.GetBytes(json), kv.Get("setupProfiles.unreadable"));
    }

    /// <summary>A null element in the calibrations array is rejected.</summary>
    [Fact]
    public void Json_NullCalibrationElement_IsRejected()
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(MakeStore(), SwiftJson.Options))!;
        node["profiles"]![0]!["calibrations"]!.AsArray().Add(null);
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<ProfileStore>(node.ToJsonString(), SwiftJson.Options));
    }

    /// <summary>One damaged profile does not cost the others; what was saved is kept aside.</summary>
    /// <param name="damaged">Which of the profiles A and B (active) is damaged.</param>
    /// <param name="left">The name of the other.</param>
    [Theory]
    [InlineData(0, "B")]
    [InlineData(1, "A")]
    public void Load_OneDamagedProfile_KeepsTheOthers(int damaged, string left)
    {
        var store = new ProfileStore(new SetupProfile("A"));
        store.Create("B");
        var node = JsonNode.Parse(JsonSerializer.Serialize(store, SwiftJson.Options))!;
        node["profiles"]![damaged]!["name"] = null;
        var bytes = Encoding.UTF8.GetBytes(node.ToJsonString());
        var kv = new MemoryKeyValueStore();
        kv.Set("setupProfiles", bytes);
        var loaded = ProfilePersistence.Load(kv);
        Assert.Equal(left, Assert.Single(loaded.Profiles).Name);
        Assert.Equal(loaded.Profiles[0].Id, loaded.ActiveID);
        Assert.Equal(bytes, kv.Get("setupProfiles.unreadable"));
        Assert.Equal(loaded, ProfilePersistence.Load(kv));
    }

    /// <summary>When the active id matches no profile, the first is active and can be changed.</summary>
    [Fact]
    public void Json_UnknownActiveId_MakesTheFirstActive()
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(new ProfileStore(new SetupProfile("A")), SwiftJson.Options))!;
        node["activeID"] = Guid.NewGuid().ToString();
        var store = JsonSerializer.Deserialize<ProfileStore>(node.ToJsonString(), SwiftJson.Options)!;
        store.Active = store.Active with { Name = "Changed" };
        Assert.Equal("Changed", store.Profiles[0].Name);
    }

    /// <summary>Corrupt bytes are kept under the backup key before the default replaces them.</summary>
    [Fact]
    public void Load_CorruptBytes_AreBackedUp()
    {
        var kv = new MemoryKeyValueStore();
        var junk = Encoding.UTF8.GetBytes("{\"profiles\":[{\"id\":");
        kv.Set("setupProfiles", junk);
        ProfilePersistence.Load(kv);
        Assert.Equal(junk, kv.Get("setupProfiles.unreadable"));
        Assert.NotEqual(junk, kv.Get("setupProfiles"));
    }

    /// <summary>A valid store is not backed up.</summary>
    [Fact]
    public void Load_ValidStore_IsNotBackedUp()
    {
        var kv = new MemoryKeyValueStore();
        ProfilePersistence.Save(MakeStore(), kv);
        ProfilePersistence.Load(kv);
        Assert.Null(kv.Get("setupProfiles.unreadable"));
    }

    /// <summary>A real file that cannot be read right now (locked) is not mistaken for a fresh install: Load returns an unsaved default and leaves the file alone.</summary>
    [Fact]
    public void Load_LockedFile_ReturnsDefaultWithoutSaving()
    {
        var dir = TempDir();
        var kv = new FileKeyValueStore(dir);
        var real = MakeStore();
        real.Create("Second");
        ProfilePersistence.Save(real, kv);
        var file = Directory.GetFiles(dir).Single();
        var before = File.ReadAllBytes(file);
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var loaded = ProfilePersistence.Load(kv);
            Assert.Equal("My Telescope", loaded.Active.Name);
            Assert.Single(loaded.Profiles);
        }
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Single(Directory.GetFiles(dir));
        Assert.Equal(real, ProfilePersistence.Load(kv));
    }

    /// <summary>Only a missing file reads as null; other read errors surface.</summary>
    [Fact]
    public void FileKeyValueStore_LockedFile_Get_Throws()
    {
        var dir = TempDir();
        var kv = new FileKeyValueStore(dir);
        kv.Set("k", new byte[] { 1 });
        using var hold = new FileStream(Directory.GetFiles(dir).Single(), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.ThrowsAny<IOException>(() => kv.Get("k"));
        Assert.Null(kv.Get("other"));
        Assert.Null(new FileKeyValueStore(Path.Combine(dir, "gone", "deeper")).Get("k"));
    }

    /// <summary>A profile store whose mountCalibration is damaged takes the backup-and-default path.</summary>
    /// <param name="mountJson">The damaged mountCalibration value.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"responses\":null,\"rate\":3,\"zoom\":1,\"lens\":\"wide\",\"date\":0}")]
    [InlineData("{\"responses\":[\"azimuth\"],\"rate\":3,\"zoom\":1,\"lens\":\"wide\",\"date\":0}")]
    public void Load_DamagedMountCalibration_BacksUpAndReturnsDefault(string mountJson)
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(MakeStore(), SwiftJson.Options))!;
        node["profiles"]![0]!["mountCalibration"] = JsonNode.Parse(mountJson);
        var bytes = Encoding.UTF8.GetBytes(node.ToJsonString());
        var kv = new MemoryKeyValueStore();
        kv.Set("setupProfiles", bytes);
        var loaded = ProfilePersistence.Load(kv);
        Assert.Equal("My Telescope", loaded.Active.Name);
        Assert.Null(loaded.Active.MountCalibration);
        Assert.Equal(bytes, kv.Get("setupProfiles.unreadable"));
    }

    /// <summary>A store that cannot be encoded (a NaN setting) is not saved, Save returns false and the old value stays.</summary>
    [Fact]
    public void Save_NonFiniteValue_ReturnsFalseAndKeepsOldData()
    {
        var kv = new MemoryKeyValueStore();
        var good = MakeStore();
        Assert.True(ProfilePersistence.Save(good, kv));
        var bad = new ProfileStore(new SetupProfile("Bad", cameraSettings: CameraSettings.Default with { Zoom = double.NaN }));
        Assert.False(ProfilePersistence.Save(bad, kv));
        Assert.Equal(good, ProfilePersistence.Load(kv));
        Assert.False(ProfilePersistence.Save(new ProfileStore(new SetupProfile("Inf", cameraSettings: CameraSettings.Default with { Iso = double.PositiveInfinity })), kv));
    }
}
