// windows/CollimationBuddy.Core.Tests/HistoryStoreTests.cs
// Purpose:
//   Tests for HistoryStore.cs: the Swift HistoryStoreTests, plus a corrupt history file, a missing
//   directory, picture bytes, concurrent use and the shared file layout.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for the history store.</summary>
public class HistoryStoreTests
{
    /// <summary>First profile id.</summary>
    private static readonly Guid A = Guid.NewGuid();

    /// <summary>Second profile id.</summary>
    private static readonly Guid B = Guid.NewGuid();

    /// <summary>A fresh temporary directory path (not created).</summary>
    /// <returns>The path.</returns>
    private static string Dir() => Path.Combine(Path.GetTempPath(), "cb-history-" + Guid.NewGuid());

    /// <summary>Builds an entry.</summary>
    /// <param name="profile">The profile id.</param>
    /// <param name="seconds">Start time, Unix seconds.</param>
    /// <param name="after">Whether it has an "after" reading.</param>
    /// <returns>The entry.</returns>
    private static SessionLogEntry Entry(Guid profile, double seconds, bool after = false) =>
        new(Guid.NewGuid(), profile, DateTimeOffset.FromUnixTimeSeconds((long)seconds), new LoggedReading(AnalysisMode.Coarse, 0.05, SeeingRating.Fair),
            after ? new LoggedReading(AnalysisMode.Coarse, 0.007, SeeingRating.Good) : null,
            after ? DateTimeOffset.FromUnixTimeSeconds((long)seconds + 600) : null);

    /// <summary>Entries come back newest first after a reload.</summary>
    [Fact]
    public void SavesAndReloadsNewestFirst()
    {
        var dir = Dir();
        var older = Entry(A, 1000, true);
        var newer = Entry(A, 2000);
        var store = new HistoryStore(dir);
        store.Save(older);
        store.Save(newer);
        Assert.Equal(new[] { newer, older }, new HistoryStore(dir).Entries(A));
    }

    /// <summary>An entry without "after" survives a reload.</summary>
    [Fact]
    public void EntryWithoutAfterSurvivesReload()
    {
        var dir = Dir();
        var e = Entry(A, 1000);
        new HistoryStore(dir).Save(e);
        Assert.Equal(new[] { e }, new HistoryStore(dir).Entries(A));
    }

    /// <summary>Saving again replaces by id.</summary>
    [Fact]
    public void SavingAgainReplaces()
    {
        var store = new HistoryStore(Dir());
        var e = Entry(A, 1000);
        store.Save(e);
        e = e with { After = new LoggedReading(AnalysisMode.Fine, 0.01, null) };
        store.Save(e);
        Assert.Equal(new[] { e }, store.Entries(A));
    }

    /// <summary>Saving again keeps the picture flags the caller's copy lacks.</summary>
    [Fact]
    public void SavingAgainKeepsPictureFlags()
    {
        var store = new HistoryStore(Dir());
        var e = Entry(A, 1000);
        store.Save(e);
        store.SetPicture(new byte[] { 1 }, e.Id, false);
        store.Save(e with { After = new LoggedReading(AnalysisMode.Coarse, 0.007, null) });
        Assert.True(store.Entries(A)[0].HasBeforePicture);
    }

    /// <summary>Pictures set their flags and read back after a reload.</summary>
    [Fact]
    public void PicturesSetFlagsAndReadBack()
    {
        var dir = Dir();
        var store = new HistoryStore(dir);
        var e = Entry(A, 1000);
        store.Save(e);
        store.SetPicture(new byte[] { 1, 2, 3 }, e.Id, false);
        var reloaded = new HistoryStore(dir);
        Assert.Equal(new byte[] { 1, 2, 3 }, reloaded.Picture(e.Id, false));
        Assert.Null(reloaded.Picture(e.Id, true));
        Assert.True(reloaded.Entries(A)[0].HasBeforePicture);
        Assert.False(reloaded.Entries(A)[0].HasAfterPicture);
    }

    /// <summary>A picture for an unknown entry is ignored and writes nothing.</summary>
    [Fact]
    public void SetPicture_UnknownEntry_WritesNothing()
    {
        var dir = Dir();
        var store = new HistoryStore(dir);
        store.SetPicture(new byte[] { 1 }, Guid.NewGuid(), false);
        Assert.Empty(Directory.GetFiles(dir));
    }

    /// <summary>Picture bytes round-trip exactly, including binary values and an empty picture.</summary>
    [Fact]
    public void HistoryStore_Pictures_RoundTripBytes()
    {
        var dir = Dir();
        var store = new HistoryStore(dir);
        var e = Entry(A, 1000);
        store.Save(e);
        var all = Enumerable.Range(0, 256).Select(i => (byte)i).Concat(new byte[] { 0xFF, 0xD8, 0, 0, 0xFF, 0xD9 }).ToArray();
        store.SetPicture(all, e.Id, false);
        store.SetPicture(Array.Empty<byte>(), e.Id, true);
        var reloaded = new HistoryStore(dir);
        Assert.Equal(all, reloaded.Picture(e.Id, false));
        Assert.Equal(Array.Empty<byte>(), reloaded.Picture(e.Id, true));
        Assert.True(File.Exists(Path.Combine(dir, $"{e.Id.ToString().ToUpperInvariant()}-before.jpg")));
        Assert.True(File.Exists(Path.Combine(dir, $"{e.Id.ToString().ToUpperInvariant()}-after.jpg")));
    }

    /// <summary>Delete removes the entry and its pictures.</summary>
    [Fact]
    public void DeleteRemovesPictures()
    {
        var dir = Dir();
        var store = new HistoryStore(dir);
        var e = Entry(A, 1000);
        store.Save(e);
        store.SetPicture(new byte[] { 1 }, e.Id, false);
        store.SetPicture(new byte[] { 2 }, e.Id, true);
        store.Delete(e.Id);
        Assert.Empty(store.Entries(A));
        Assert.Equal(new[] { "history.json" }, Directory.GetFiles(dir).Select(Path.GetFileName).ToArray());
        Assert.Empty(new HistoryStore(dir).Entries(A));
    }

    /// <summary>DeleteAll removes one profile's entries and pictures only.</summary>
    [Fact]
    public void DeleteAllForProfileKeepsOthers()
    {
        var store = new HistoryStore(Dir());
        var ea = Entry(A, 1000);
        var eb = Entry(B, 1500);
        store.Save(ea);
        store.Save(eb);
        store.SetPicture(new byte[] { 1 }, ea.Id, false);
        store.DeleteAll(A);
        Assert.Empty(store.Entries(A));
        Assert.Null(store.Picture(ea.Id, false));
        Assert.Equal(new[] { eb }, store.Entries(B));
    }

    /// <summary>A missing directory is created and the store is empty.</summary>
    [Fact]
    public void HistoryStore_MissingDirectory_ReturnsEmpty()
    {
        var dir = Path.Combine(Dir(), "a", "b");
        var store = new HistoryStore(dir);
        Assert.Empty(store.Entries(A));
        Assert.Null(store.Picture(Guid.NewGuid(), false));
        Assert.True(Directory.Exists(dir));
        store.Save(Entry(A, 1));
        Assert.Single(new HistoryStore(dir).Entries(A));
    }

    /// <summary>One corrupt element in history.json does not lose the others.</summary>
    [Fact]
    public void HistoryStore_OneCorruptFile_KeepsOtherEntries()
    {
        var dir = Dir();
        var good1 = Entry(A, 1000);
        var good2 = Entry(A, 2000, true);
        var seed = new HistoryStore(dir);
        seed.Save(good1);
        seed.Save(good2);
        var path = Path.Combine(dir, "history.json");
        var text = File.ReadAllText(path);
        // Insert a broken entry (right keys, a wrong type) and a non-object between the good ones.
        text = text.Insert(1, "{\"id\":\"AAAAAAAA-2222-3333-4444-555555555555\",\"started\":\"yesterday\"},42,");
        File.WriteAllText(path, text);
        Assert.Equal(new[] { good2, good1 }, new HistoryStore(dir).Entries(A));
    }

    /// <summary>A history.json that is not JSON at all loads as empty, keeps working, and is copied aside before the first write.</summary>
    /// <param name="content">The file content.</param>
    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("{\"not\":\"an array\"}")]
    [InlineData("[{\"id\":")]
    public void HistoryStore_CorruptFile_LoadsEmptyAndIsPreservedOnWrite(string content)
    {
        var dir = Dir();
        Directory.CreateDirectory(dir);
        var bytes = Encoding.UTF8.GetBytes(content);
        File.WriteAllBytes(Path.Combine(dir, "history.json"), bytes);
        var store = new HistoryStore(dir);
        Assert.Empty(store.Entries(A));
        Assert.Empty(Directory.GetFiles(dir, "history.json.corrupt-*"));
        var e = Entry(A, 5);
        store.Save(e);
        store.Save(Entry(A, 6));
        Assert.Equal(2, new HistoryStore(dir).Entries(A).Count);
        var kept = Assert.Single(Directory.GetFiles(dir, "history.json.corrupt-*"));
        Assert.Equal(bytes, File.ReadAllBytes(kept));
    }

    /// <summary>A truncated file stays on disk (copied aside) after a Delete too.</summary>
    [Fact]
    public void HistoryStore_TruncatedFile_PreservedAfterDelete()
    {
        var dir = Dir();
        var seed = new HistoryStore(dir);
        seed.Save(Entry(A, 1));
        seed.Save(Entry(A, 2));
        var path = Path.Combine(dir, "history.json");
        var whole = File.ReadAllBytes(path);
        var truncated = whole.Take(whole.Length - 20).ToArray();
        File.WriteAllBytes(path, truncated);
        new HistoryStore(dir).Delete(Guid.NewGuid());
        Assert.Equal(truncated, File.ReadAllBytes(Assert.Single(Directory.GetFiles(dir, "history.json.corrupt-*"))));
    }

    /// <summary>An entry this build cannot read (an unknown mode, as a newer build might write) survives later writes and is not returned.</summary>
    [Fact]
    public void HistoryStore_UnreadableEntry_SurvivesSave()
    {
        var dir = Dir();
        var good = Entry(A, 1000);
        var seed = new HistoryStore(dir);
        seed.Save(good);
        var path = Path.Combine(dir, "history.json");
        var future = "{\"id\":\"BBBBBBBB-2222-3333-4444-555555555555\",\"profileID\":\"" + A.ToString().ToUpperInvariant()
            + "\",\"started\":5,\"before\":{\"mode\":\"ultraFine\",\"error\":0.1},\"hasBeforePicture\":false,\"hasAfterPicture\":false,\"extra\":[1,2]}";
        File.WriteAllText(path, File.ReadAllText(path).TrimEnd().TrimEnd(']') + "," + future + "]");
        var store = new HistoryStore(dir);
        Assert.Equal(new[] { good }, store.Entries(A));
        var added = Entry(A, 2000);
        store.Save(added);
        store.Delete(good.Id);
        Assert.Equal(new[] { added }, new HistoryStore(dir).Entries(A));
        var text = File.ReadAllText(path);
        Assert.Contains("ultraFine", text);
        Assert.Contains("\"extra\":[1,2]", text);
        Assert.Empty(Directory.GetFiles(dir, "history.json.corrupt-*"));
        // A third generation still carries it.
        new HistoryStore(dir).Save(Entry(A, 3000));
        Assert.Contains("ultraFine", File.ReadAllText(path));
    }

    /// <summary>A null in a required field makes the entry unreadable (kept, not returned), as Swift would reject it.</summary>
    [Fact]
    public void HistoryStore_NullBefore_IsUnreadableAndKept()
    {
        var dir = Dir();
        var seed = new HistoryStore(dir);
        var e = Entry(A, 1000);
        seed.Save(e);
        var path = Path.Combine(dir, "history.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        node[0]!["before"] = null;
        File.WriteAllText(path, node.ToJsonString());
        var store = new HistoryStore(dir);
        Assert.Empty(store.Entries(A));
        store.Save(Entry(A, 2000));
        Assert.Contains("\"before\":null", File.ReadAllText(path));
    }

    /// <summary>A null in a required entry field is rejected by the reader.</summary>
    [Fact]
    public void SessionLogEntry_NullBefore_IsRejected()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Entry(A, 1), SwiftJson.Options))!;
        node["before"] = null;
        Assert.ThrowsAny<Exception>(() => System.Text.Json.JsonSerializer.Deserialize<SessionLogEntry>(node.ToJsonString(), SwiftJson.Options));
    }

    /// <summary>A picture file that is missing for an entry flagged with one reads as null.</summary>
    [Fact]
    public void Picture_FileMissing_ReturnsNull()
    {
        var dir = Dir();
        var store = new HistoryStore(dir);
        var e = Entry(A, 1000);
        store.Save(e);
        store.SetPicture(new byte[] { 1 }, e.Id, false);
        File.Delete(Path.Combine(dir, $"{e.Id.ToString().ToUpperInvariant()}-before.jpg"));
        Assert.Null(store.Picture(e.Id, false));
    }

    /// <summary>Many threads saving at once lose nothing and leave no temporary files.</summary>
    [Fact]
    public void ConcurrentSaves_AreAllKept()
    {
        var dir = Dir();
        var store = new HistoryStore(dir);
        var entries = Enumerable.Range(0, 40).Select(i => Entry(A, 1000 + i)).ToList();
        Parallel.ForEach(entries, e =>
        {
            store.Save(e);
            store.SetPicture(new byte[] { 1 }, e.Id, false);
            store.Entries(A);
        });
        Assert.Equal(40, new HistoryStore(dir).Entries(A).Count);
        Assert.DoesNotContain(Directory.GetFiles(dir), f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    /// <summary>The standard location is under the user's local application data.</summary>
    [Fact]
    public void Standard_IsUnderLocalAppData()
    {
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CollimationBuddy", "History"),
            HistoryStore.StandardDirectory());
    }

    /// <summary>history.json that is locked at open loads nothing but is not replaced: after the lock goes, saving keeps the old entries.</summary>
    [Fact]
    public void HistoryStore_LockedFile_IsNotReplaced()
    {
        var dir = Dir();
        var old1 = Entry(A, 1000);
        var old2 = Entry(A, 2000, true);
        var seed = new HistoryStore(dir);
        seed.Save(old1);
        seed.Save(old2);
        var path = Path.Combine(dir, "history.json");
        var before = File.ReadAllBytes(path);
        HistoryStore store;
        var added = Entry(A, 3000);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new HistoryStore(dir);
            Assert.Empty(store.Entries(A));
            Assert.False(store.Save(added));
            store.Delete(old1.Id);
            store.DeleteAll(A);
        }
        Assert.Equal(before, File.ReadAllBytes(path));
        var later = Entry(A, 4000);
        Assert.True(store.Save(later));
        Assert.Equal(new[] { later, added, old2, old1 }, store.Entries(A));
        Assert.Equal(new[] { later, added, old2, old1 }, new HistoryStore(dir).Entries(A));
    }

    /// <summary>A missing history.json is an empty history, not a failed read.</summary>
    [Fact]
    public void HistoryStore_MissingFile_IsNotAFailedRead()
    {
        var store = new HistoryStore(Dir());
        Assert.True(store.Save(Entry(A, 1)));
    }

    /// <summary>An entry with a non-finite number is refused without breaking the store for later saves and deletes.</summary>
    [Fact]
    public void Save_NonFiniteEntry_ReturnsFalseAndStoreKeepsWorking()
    {
        var dir = Dir();
        var store = new HistoryStore(dir);
        var good = Entry(A, 1000);
        Assert.True(store.Save(good));
        var bad = good with { Id = Guid.NewGuid(), Before = new LoggedReading(AnalysisMode.Coarse, double.NaN, null) };
        Assert.False(store.Save(bad));
        Assert.False(store.Save(good with { Before = new LoggedReading(AnalysisMode.Coarse, double.PositiveInfinity, null) }));
        var next = Entry(A, 2000);
        Assert.True(store.Save(next));
        store.Delete(next.Id);
        Assert.Equal(new[] { good }, store.Entries(A));
        Assert.Equal(new[] { good }, new HistoryStore(dir).Entries(A));
    }
}
