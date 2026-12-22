// windows/CollimationBuddy.ViewModels.Tests/UiThread.cs
// Purpose:
//   Runs a test body on one pumped thread, standing in for the app's UI thread.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using CollimationBuddy.ViewModels;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>A single-threaded synchronization context with its own thread.</summary>
internal sealed class UiThread : SynchronizationContext
{
    /// <summary>Real time a test body may take before it counts as hung.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>Work waiting for the thread.</summary>
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();

    /// <inheritdoc/>
    public override void Post(SendOrPostCallback d, object? state)
    {
        try { queue.Add((d, state)); }
        catch (InvalidOperationException) { } // the test is over; late work has nowhere to go
    }

    /// <summary>Runs <paramref name="body"/> on a fresh UI thread and waits for it.</summary>
    /// <param name="body">The test; its continuations come back to the same thread.</param>
    /// <returns>A task that fails with the first exception from the body or from posted work.</returns>
    public static Task RunAsync(Func<UiContext, Task> body)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var context = new UiThread();
            SetSynchronizationContext(context);
            Exception? failure = null;
            try
            {
                Task task = body(new UiContext(context));
                task.ContinueWith(_ => context.queue.CompleteAdding(), TaskScheduler.Default);
                using var timeout = new CancellationTokenSource(Limit);
                foreach (var (callback, state) in context.queue.GetConsumingEnumerable(timeout.Token))
                {
                    try { callback(state); }
                    catch (Exception e) { failure ??= e; }
                }
                if (task.IsFaulted) failure ??= task.Exception!.InnerException;
            }
            catch (OperationCanceledException) { failure = new TimeoutException("The test body did not finish."); }
            catch (Exception e) { failure = e; }
            if (failure is null) done.SetResult();
            else done.SetException(ExceptionDispatchInfo.Capture(failure).SourceException);
        })
        { IsBackground = true, Name = "Test UI" };
        thread.Start();
        return done.Task;
    }

    /// <summary>Waits, letting the UI thread work, until a condition holds.</summary>
    /// <param name="condition">Checked on the UI thread.</param>
    /// <param name="what">Named in the failure.</param>
    /// <returns>A task that fails after 10 real seconds.</returns>
    /// <exception cref="TimeoutException">When the condition does not hold within 10 real seconds.</exception>
    public static async Task WaitFor(Func<bool> condition, string what = "condition")
    {
        long end = Environment.TickCount64 + 10_000;
        while (!condition())
        {
            if (Environment.TickCount64 > end) throw new TimeoutException($"Timed out waiting for: {what}");
            await Task.Delay(1);
        }
    }
}
