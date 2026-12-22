// windows/CollimationBuddy.ViewModels/BackgroundSaver.cs
// Purpose:
//   Runs file work in order, off the UI thread.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.ViewModels;

/// <summary>
/// One queue for all the session's file work: jobs run one at a time on the thread pool, in the order they were
/// asked for. Safe to call from any thread.
/// </summary>
public sealed class BackgroundSaver
{
    /// <summary>Guards the fields below; held only briefly, never while a job runs.</summary>
    private readonly object gate = new();

    /// <summary>Jobs waiting to run. A job with a key can be replaced while it waits.</summary>
    private readonly LinkedList<(string? Key, Action Work)> waiting = new();

    /// <summary>How often a write is tried before it counts as failed.</summary>
    private const int Tries = 3;

    /// <summary>The wait between tries, milliseconds; long enough for a virus scanner to let go of a small file.</summary>
    private const int RetryDelay = 50;

    /// <summary>The newest write of each key that failed; tried again with the next save or flush.</summary>
    private readonly Dictionary<string, Func<bool>> failed = new();

    /// <summary>True while a worker is emptying the queue.</summary>
    private bool working;

    /// <summary>Called on a worker thread when a write has failed every try. It is kept, and tried again later.</summary>
    public Action? SaveFailed { get; init; }

    /// <summary>
    /// Queues a write, with those that failed earlier. A write with the same key that has not started yet, or that
    /// failed, is replaced.
    /// </summary>
    /// <param name="key">What is being written.</param>
    /// <param name="write">The write; false (or an exception) when it failed.</param>
    public void Enqueue(string key, Func<bool> write)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(write);
        lock (gate)
        {
            failed.Remove(key);
            AddFailed();
            AddWrite(key, write);
        }
    }

    /// <summary>Runs work after everything queued before it.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="work">The work.</param>
    /// <returns>Its result, or its exception.</returns>
    public Task<T> RunAsync<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            Add(null, () =>
            {
                try { done.SetResult(work()); }
                catch (Exception e) { done.SetException(e); } // every exception, or the caller would wait for ever
            });
        }
        return done.Task;
    }

    /// <summary>Tries again what failed earlier and waits for everything queued so far.</summary>
    /// <returns>A task that completes when it has run: true when nothing is left unsaved.</returns>
    public Task<bool> FlushAsync()
    {
        lock (gate) AddFailed();
        return RunAsync(() =>
        {
            lock (gate) return failed.Count == 0;
        });
    }

    /// <summary>Queues the writes that failed earlier once more. Call with <see cref="gate"/> held.</summary>
    private void AddFailed()
    {
        foreach (var (key, write) in failed) AddWrite(key, write);
        failed.Clear();
    }

    /// <summary>Queues a write, in place of a waiting one with the same key. Call with <see cref="gate"/> held.</summary>
    /// <param name="key">What is being written.</param>
    /// <param name="write">The write.</param>
    private void AddWrite(string key, Func<bool> write)
    {
        for (var node = waiting.First; node is not null; node = node.Next)
        {
            if (node.Value.Key != key) continue;
            node.Value = (key, () => Write(key, write));
            return;
        }
        Add(key, () => Write(key, write));
    }

    /// <summary>Writes, trying a few times. A failed write is kept unless a newer one is waiting.</summary>
    /// <param name="key">What is being written.</param>
    /// <param name="write">The write.</param>
    private void Write(string key, Func<bool> write)
    {
        bool saved = false;
        try
        {
            for (int n = 1; !(saved = Succeeds()) && n < Tries; n++) Thread.Sleep(RetryDelay);
        }
        finally
        {
            if (!saved)
            {
                lock (gate)
                {
                    if (waiting.All(w => w.Key != key)) failed[key] = write;
                }
            }
        }
        if (!saved) SaveFailed?.Invoke();

        // Runs the job. Returns whether it saved; a failure is not thrown.
        bool Succeeds()
        {
            try { return write(); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }
    }

    /// <summary>Adds a job and makes sure a worker runs. Call with <see cref="gate"/> held.</summary>
    /// <param name="key">The key, or null for a job that must not be replaced.</param>
    /// <param name="work">The job.</param>
    private void Add(string? key, Action work)
    {
        waiting.AddLast((key, work));
        if (working) return;
        working = true;
        _ = Task.Run(Work);
    }

    /// <summary>Empties the queue, then ends. If a job runs out of memory, another worker does the rest.</summary>
    private void Work()
    {
        bool ended = false;
        try
        {
            while (true)
            {
                Action job;
                lock (gate)
                {
                    if (waiting.First is not { } next)
                    {
                        working = false;
                        ended = true;
                        return;
                    }
                    job = next.Value.Work;
                    waiting.RemoveFirst();
                }
                try { job(); }
                catch (Exception e) when (e is not OutOfMemoryException) { }
            }
        }
        finally
        {
            if (!ended) _ = Task.Run(Work);
        }
    }
}
