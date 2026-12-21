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

    /// <summary>True while a worker is emptying the queue.</summary>
    private bool working;

    /// <summary>Queues a write. A write with the same key that has not started yet is replaced, keeping its place.</summary>
    /// <param name="key">What is being written.</param>
    /// <param name="write">The write; a failure is ignored, as Swift ignores a failed save.</param>
    public void Enqueue(string key, Action write)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(write);
        lock (gate)
        {
            for (var node = waiting.First; node is not null; node = node.Next)
            {
                if (node.Value.Key != key) continue;
                node.Value = (key, write);
                return;
            }
            Add(key, write);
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
                catch (Exception e) when (e is not OutOfMemoryException) { done.SetException(e); }
            });
        }
        return done.Task;
    }

    /// <summary>Waits for everything queued so far.</summary>
    /// <returns>A task that completes when it has run.</returns>
    public Task FlushAsync() => RunAsync(() => true);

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

    /// <summary>Empties the queue, then ends.</summary>
    private void Work()
    {
        while (true)
        {
            Action job;
            lock (gate)
            {
                if (waiting.First is not { } next)
                {
                    working = false;
                    return;
                }
                job = next.Value.Work;
                waiting.RemoveFirst();
            }
            try { job(); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
    }
}
