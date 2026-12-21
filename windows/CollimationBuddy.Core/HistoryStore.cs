// windows/CollimationBuddy.Core/HistoryStore.cs
// Purpose:
//   The collimation history on disk (port of HistoryStore.swift): history.json plus a JPEG before/after
//   picture per entry, in one folder, with the same file names as the Swift store so either app can read it.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;

namespace CollimationBuddy.Core;

/// <summary>
/// The history store: <c>history.json</c> (a JSON array of <see cref="SessionLogEntry"/>) and
/// <c>&lt;UPPERCASE-ID&gt;-before.jpg</c> / <c>-after.jpg</c> pictures in one folder. Thread-safe (every operation
/// holds a lock); every write is atomic. Input problems never throw: a missing folder or file loads as empty.
/// Nothing readable is ever destroyed: an entry that cannot be read (damaged, or written by a newer build) is not
/// returned but is written back unchanged with the others, and a history.json that cannot be parsed at all is copied to
/// <c>history.json.corrupt-&lt;UTC time&gt;</c> before the first write replaces it. (Swift would drop either silently.)
/// Disk write failures are ignored, as Swift's <c>try?</c> does.
/// </summary>
public sealed class HistoryStore
{
    /// <summary>The name of the entries file.</summary>
    internal const string EntriesFileName = "history.json";

    /// <summary>The folder.</summary>
    private readonly string directory;

    /// <summary>Guards <see cref="all"/> and the files.</summary>
    private readonly object gate = new();

    /// <summary>Every readable entry, in file order.</summary>
    private List<SessionLogEntry> all;

    /// <summary>Entries of history.json that could not be read, kept as they were and written back with the others.</summary>
    private readonly List<JsonElement> unreadable = new();

    /// <summary>True while history.json exists but could not be parsed and has not been copied aside yet.</summary>
    private bool corruptFilePending;

    /// <summary>Opens the store, creating the folder when missing and loading the entries.</summary>
    /// <param name="directory">The folder path.</param>
    /// <exception cref="ArgumentException">When <paramref name="directory"/> is null or empty.</exception>
    public HistoryStore(string directory)
    {
        if (string.IsNullOrEmpty(directory)) throw new ArgumentException("A directory is required.", nameof(directory));
        this.directory = directory;
        try { Directory.CreateDirectory(directory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        all = LoadEntries();
    }

    /// <summary>The standard folder: <c>%LOCALAPPDATA%\CollimationBuddy\History</c>.</summary>
    /// <returns>The folder path.</returns>
    public static string StandardDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CollimationBuddy", "History");

    /// <summary>Opens the store in <see cref="StandardDirectory"/>.</summary>
    /// <returns>The store.</returns>
    public static HistoryStore Standard() => new(StandardDirectory());

    /// <summary>One profile's entries, newest first.</summary>
    /// <param name="profileID">The profile id.</param>
    /// <returns>A snapshot ordered by start time, newest first.</returns>
    public IReadOnlyList<SessionLogEntry> Entries(Guid profileID)
    {
        lock (gate) return all.Where(e => e.ProfileID == profileID).OrderByDescending(e => e.Started).ToList();
    }

    /// <summary>Inserts or replaces by id. Pictures already saved stay marked (the caller's copy may predate them).</summary>
    /// <param name="entry">The entry.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="entry"/> is null.</exception>
    public void Save(SessionLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (gate)
        {
            int i = all.FindIndex(e => e.Id == entry.Id);
            if (i >= 0)
            {
                all[i] = entry with
                {
                    HasBeforePicture = entry.HasBeforePicture || all[i].HasBeforePicture,
                    HasAfterPicture = entry.HasAfterPicture || all[i].HasAfterPicture,
                };
            }
            else all.Add(entry);
            Write();
        }
    }

    /// <summary>Saves a picture for an entry and marks the entry. Does nothing for an unknown entry or when the file cannot be written.</summary>
    /// <param name="jpeg">The picture bytes (kept as given; may be empty).</param>
    /// <param name="id">The entry id.</param>
    /// <param name="after">True for the "after" picture, false for "before".</param>
    /// <exception cref="ArgumentNullException">When <paramref name="jpeg"/> is null.</exception>
    public void SetPicture(byte[] jpeg, Guid id, bool after)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        lock (gate)
        {
            int i = all.FindIndex(e => e.Id == id);
            if (i < 0) return;
            try { AtomicFile.WriteAllBytes(PicturePath(id, after), jpeg); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            all[i] = after ? all[i] with { HasAfterPicture = true } : all[i] with { HasBeforePicture = true };
            Write();
        }
    }

    /// <summary>Reads a picture.</summary>
    /// <param name="id">The entry id.</param>
    /// <param name="after">True for the "after" picture, false for "before".</param>
    /// <returns>The bytes, or null when there is no such file.</returns>
    public byte[]? Picture(Guid id, bool after)
    {
        lock (gate)
        {
            try { return File.ReadAllBytes(PicturePath(id, after)); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>Deletes an entry and its pictures.</summary>
    /// <param name="id">The entry id; an unknown id changes nothing.</param>
    public void Delete(Guid id)
    {
        lock (gate)
        {
            RemovePictures(id);
            all.RemoveAll(e => e.Id == id);
            Write();
        }
    }

    /// <summary>Deletes every entry of a profile, with their pictures.</summary>
    /// <param name="profileID">The profile id.</param>
    public void DeleteAll(Guid profileID)
    {
        lock (gate)
        {
            foreach (var e in all.Where(e => e.ProfileID == profileID)) RemovePictures(e.Id);
            all.RemoveAll(e => e.ProfileID == profileID);
            Write();
        }
    }

    /// <summary>The file of a picture: <c>&lt;UPPERCASE-ID&gt;-before.jpg</c> or <c>-after.jpg</c>, as Swift names it.</summary>
    /// <param name="id">The entry id.</param>
    /// <param name="after">True for the "after" picture.</param>
    /// <returns>The full path.</returns>
    private string PicturePath(Guid id, bool after) =>
        Path.Combine(directory, $"{id.ToString("D").ToUpperInvariant()}-{(after ? "after" : "before")}.jpg");

    /// <summary>Removes both pictures of an entry, ignoring missing files.</summary>
    /// <param name="id">The entry id.</param>
    private void RemovePictures(Guid id)
    {
        foreach (var after in new[] { false, true })
        {
            try { File.Delete(PicturePath(id, after)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Writes history.json atomically; failures are ignored.</summary>
    private void Write()
    {
        var path = Path.Combine(directory, EntriesFileName);
        try
        {
            if (corruptFilePending)
            {
                File.Copy(path, path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", System.Globalization.CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N")[..6]);
                corruptFilePending = false;
            }
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartArray();
                foreach (var e in all) JsonSerializer.Serialize(writer, e, SwiftJson.Options);
                foreach (var raw in unreadable) raw.WriteTo(writer);
                writer.WriteEndArray();
            }
            AtomicFile.WriteAllBytes(path, stream.ToArray());
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Reads history.json, skipping entries that cannot be read.</summary>
    /// <returns>The readable entries; empty when the file is missing or not a JSON array.</returns>
    private List<SessionLogEntry> LoadEntries()
    {
        var entries = new List<SessionLogEntry>();
        byte[] data;
        try { data = File.ReadAllBytes(Path.Combine(directory, EntriesFileName)); }
        catch (IOException) { return entries; }
        catch (UnauthorizedAccessException) { return entries; }
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                corruptFilePending = true;
                return entries;
            }
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                try
                {
                    if (element.Deserialize<SessionLogEntry>(SwiftJson.Options) is { } entry) entries.Add(entry);
                    else unreadable.Add(element.Clone());
                }
                catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException)
                {
                    // Not returned, but kept for the next write.
                    unreadable.Add(element.Clone());
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON (or truncated): nothing is trusted; the file is copied aside before the first write.
            corruptFilePending = true;
            entries.Clear();
            unreadable.Clear();
        }
        return entries;
    }
}
