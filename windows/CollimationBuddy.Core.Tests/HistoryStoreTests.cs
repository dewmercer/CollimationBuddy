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

    /// <summary>A history.json that is not JSON at all loads as empty, and the store keeps working and saving.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("{\"not\":\"an array\"}")]
    [InlineData("[{\"id\":")]
    public void HistoryStore_CorruptFile_LoadsEmptyAndRecovers(string content)
    {
        var dir = Dir();
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "history.json"), Encoding.UTF8.GetBytes(content));
        var store = new HistoryStore(dir);
        Assert.Empty(store.Entries(A));
        var e = Entry(A, 5);
        store.Save(e);
        Assert.Equal(new[] { e }, new HistoryStore(dir).Entries(A));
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
}
