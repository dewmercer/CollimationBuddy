// windows/CollimationBuddy.Core/ProfilePersistence.cs
// Purpose:
//   Saves the telescope profiles (port of ProfilePersistence.swift) in a small key-value store, the
//   Windows replacement for UserDefaults, and builds the first profile when nothing valid is saved.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text;
using System.Text.Json;

namespace CollimationBuddy.Core;

/// <summary>Where small settings are kept: the Windows replacement for Swift's <c>UserDefaults</c> data values.</summary>
public interface IKeyValueStore
{
    /// <summary>Reads a value.</summary>
    /// <param name="key">The key; not empty.</param>
    /// <returns>The saved bytes, or null when nothing was ever saved.</returns>
    /// <exception cref="ArgumentException">When <paramref name="key"/> is empty.</exception>
    /// <exception cref="IOException">When a value exists but cannot be read now (for example it is locked).</exception>
    /// <exception cref="UnauthorizedAccessException">When a value exists but access is denied.</exception>
    byte[]? Get(string key);

    /// <summary>Saves a value, replacing any earlier one.</summary>
    /// <param name="key">The key; not empty.</param>
    /// <param name="value">The bytes; may be empty.</param>
    /// <exception cref="ArgumentException">When <paramref name="key"/> is empty.</exception>
    /// <exception cref="IOException">When the value cannot be written.</exception>
    void Set(string key, byte[] value);
}

/// <summary>
/// A key-value store with one file per key in a directory. Writes are atomic (temporary file, then rename).
/// The file name is the key with every character outside lower-case letters, digits, '-' and '_' written as
/// %XX per UTF-8 byte, between "key-" and ".bin": any key is a safe, case-distinct name on Windows.
/// </summary>
public sealed class FileKeyValueStore : IKeyValueStore
{
    /// <summary>The directory holding the files.</summary>
    private readonly string directory;

    /// <summary>Serialises writers in this process.</summary>
    private readonly object gate = new();

    /// <summary>Creates the store; the directory is created when missing (failure to create it is ignored until a write).</summary>
    /// <param name="directory">The directory path.</param>
    /// <exception cref="ArgumentException">When <paramref name="directory"/> is null or empty.</exception>
    public FileKeyValueStore(string directory)
    {
        if (string.IsNullOrEmpty(directory)) throw new ArgumentException("A directory is required.", nameof(directory));
        this.directory = directory;
        try { Directory.CreateDirectory(directory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Reads a value.</summary>
    /// <param name="key">The key; not empty.</param>
    /// <returns>The bytes, or null only when the file (or its directory) does not exist.</returns>
    /// <exception cref="ArgumentException">When <paramref name="key"/> is empty.</exception>
    /// <exception cref="IOException">When the file exists but cannot be read now (for example a sharing violation).</exception>
    /// <exception cref="UnauthorizedAccessException">When access is denied.</exception>
    public byte[]? Get(string key)
    {
        var path = PathFor(key);
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>Saves a value atomically.</summary>
    /// <param name="key">The key; not empty.</param>
    /// <param name="value">The bytes.</param>
    /// <exception cref="ArgumentException">When <paramref name="key"/> is empty.</exception>
    /// <exception cref="IOException">When the file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">When the directory is not writable.</exception>
    public void Set(string key, byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var path = PathFor(key);
        lock (gate)
        {
            Directory.CreateDirectory(directory);
            AtomicFile.WriteAllBytes(path, value);
        }
    }

    /// <summary>The file for a key.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The full path.</returns>
    /// <exception cref="ArgumentException">When <paramref name="key"/> is empty.</exception>
    private string PathFor(string key)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("A key is required.", nameof(key));
        var name = new StringBuilder("key-");
        foreach (var b in Encoding.UTF8.GetBytes(key))
        {
            char c = (char)b;
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_') name.Append(c);
            else name.Append('%').Append(b.ToString("X2"));
        }
        return Path.Combine(directory, name.Append(".bin").ToString());
    }
}

/// <summary>
/// Saves the telescope profiles under one key as JSON (the Swift encoding) and builds the first profile when
/// nothing valid is saved. The Swift migration from the single setup that earlier Apple versions saved is not ported.
/// </summary>
public static class ProfilePersistence
{
    /// <summary>The key the store is saved under (the same as Swift's <c>UserDefaults</c> key).</summary>
    internal const string Key = "setupProfiles";

    /// <summary>The key where bytes that could not be read as a profile store are kept before a fresh store replaces them.</summary>
    public const string UnreadableKey = Key + ".unreadable";

    /// <summary>The name of the first profile.</summary>
    public const string FirstProfileName = "My Telescope";

    /// <summary>
    /// Loads the saved store. When nothing valid is saved (never saved, empty, corrupt, truncated, or not a
    /// profile store) it builds one profile, saves it and returns it; it never throws for bad data. When only some profiles are
    /// damaged, the others are kept. A corrupt or newer-version value is first copied to the key <c>setupProfiles.unreadable</c>, so it is not lost. When a saved value exists but cannot be
    /// read right now (locked, access denied) it returns a default store WITHOUT saving, so the real data is left alone.
    /// </summary>
    /// <param name="store">Where the profiles are kept.</param>
    /// <param name="defaultOrientation">
    /// The first profile's orientation when nothing was saved. Default <c>new ImageOrientation()</c>, Swift's default
    /// (the iPhone turns its landscape sensor upright); the Windows app passes an unrotated orientation, because a USB
    /// camera on Windows needs no turn, as with the Mac.
    /// </param>
    /// <returns>The saved store, or a fresh one.</returns>
    public static ProfileStore Load(IKeyValueStore store, ImageOrientation? defaultOrientation = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        byte[]? data;
        bool readable = true;
        try { data = store.Get(Key); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            data = null;
            readable = false;
        }
        if (data is not null && TryDecode(data) is { } saved) return saved;
        var fresh = new ProfileStore(new SetupProfile(FirstProfileName, orientation: defaultOrientation ?? new ImageOrientation(),
            cameraSettings: CameraSettings.Default));
        if (!readable) return fresh;
        if (data is { Length: > 0 })
        {
            fresh = ProfileStore.Salvaged(data) ?? fresh;
            try { store.Set(UnreadableKey, data); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return fresh; }
        }
        Save(fresh, store);
        return fresh;
    }

    /// <summary>Saves the store.</summary>
    /// <param name="profiles">The store to save.</param>
    /// <param name="store">Where the profiles are kept.</param>
    /// <returns>True when saved; false when the store could not be encoded (a non-finite number) or written (Swift's <c>try?</c> hides both).</returns>
    public static bool Save(ProfileStore profiles, IKeyValueStore store)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            store.Set(Key, JsonSerializer.SerializeToUtf8Bytes(profiles, SwiftJson.Options));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Decodes saved bytes.</summary>
    /// <param name="data">The saved bytes.</param>
    /// <returns>The store, or null when the bytes are not a valid profile store.</returns>
    private static ProfileStore? TryDecode(byte[] data)
    {
        try { return JsonSerializer.Deserialize<ProfileStore>(data, SwiftJson.Options); }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException)
        {
            return null;
        }
    }
}
