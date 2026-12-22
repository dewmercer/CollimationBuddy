// windows/CollimationBuddy.ViewModels/UiContext.cs
// Purpose:
//   The one thread all session and view model state lives on, without naming a UI framework.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.ViewModels;

/// <summary>
/// The UI thread, as a synchronization context (stands in for Swift's <c>@MainActor</c>). Create it on that thread.
/// Never block it on a session or mount call: they need it to finish.
/// </summary>
public sealed class UiContext
{
    /// <summary>Where posted work goes.</summary>
    private readonly SynchronizationContext context;

    /// <summary>The managed id of the UI thread.</summary>
    private readonly int threadId = Environment.CurrentManagedThreadId;

    /// <summary>Wraps the current thread's context. Call on the UI thread.</summary>
    /// <param name="context">That thread's synchronization context (WinUI: <c>DispatcherQueueSynchronizationContext</c>).</param>
    /// <exception cref="ArgumentNullException">When <paramref name="context"/> is null.</exception>
    /// <exception cref="InvalidOperationException">When <paramref name="context"/> is not the current one.</exception>
    public UiContext(SynchronizationContext context)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
        if (SynchronizationContext.Current != context)
            throw new InvalidOperationException("Create the UI context on the UI thread, with its context current.");
        Scheduler = TaskScheduler.FromCurrentSynchronizationContext();
    }

    /// <summary>Runs tasks on the UI thread; given to the mount coordinator.</summary>
    public TaskScheduler Scheduler { get; }

    /// <summary>True on the UI thread.</summary>
    public bool IsCurrent => Environment.CurrentManagedThreadId == threadId;

    /// <summary>Queues work for the UI thread; never runs it at once.</summary>
    /// <param name="action">The work.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="action"/> is null.</exception>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        context.Post(static a => ((Action)a!)(), action);
    }

    /// <summary>Guards code that touches session state.</summary>
    /// <exception cref="InvalidOperationException">When called from another thread.</exception>
    public void VerifyAccess()
    {
        if (!IsCurrent) throw new InvalidOperationException("Call this on the UI thread.");
    }
}
