// windows/CollimationBuddy.ViewModels.Tests/MemoryStore.cs
// Purpose:
//   An in-memory key-value store that can pretend to be locked.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Settings kept in memory; safe from any thread.</summary>
internal sealed class MemoryStore : IKeyValueStore
{
    /// <summary>The saved values.</summary>
    public ConcurrentDictionary<string, byte[]> Values { get; } = new();

    /// <summary>While true every read fails, as when another program holds the files.</summary>
    public bool Locked { get; set; }

    /// <summary>The one key that cannot be read, or null for none.</summary>
    public string? LockedKey { get; set; }

    /// <inheritdoc/>
    public byte[]? Get(string key)
    {
        if (Locked || key == LockedKey) throw new IOException("locked");
        return Values.TryGetValue(key, out var v) ? v : null;
    }

    /// <summary>Decides whether a write of this key fails; null for never.</summary>
    public Func<string, bool>? FailSet { get; set; }

    /// <summary>Runs before each write, on the writing thread; may block, as a stuck disk does.</summary>
    public Action? BeforeSet { get; set; }

    /// <inheritdoc/>
    public void Set(string key, byte[] value)
    {
        BeforeSet?.Invoke();
        if (FailSet?.Invoke(key) == true) throw new IOException("sharing violation");
        Values[key] = value;
    }
}
