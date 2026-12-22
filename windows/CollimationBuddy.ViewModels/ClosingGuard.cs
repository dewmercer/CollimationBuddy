// windows/CollimationBuddy.ViewModels/ClosingGuard.cs
// Purpose:
//   Ends the session once before the app closes, and tells the user what did not end.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.ViewModels;

/// <summary>Closes the app safely: the session ends first, and the user hears what they must act on. UI thread only.</summary>
/// <param name="shutdown">Ends the session.</param>
/// <param name="tell">Shows a message and completes when the user has read it.</param>
public sealed class ClosingGuard(Func<Task<ShutdownProblems>> shutdown, Func<string, Task> tell)
{
    /// <summary>The closing, once begun.</summary>
    private Task? closing;

    /// <summary>True once closing has begun.</summary>
    public bool IsClosing => closing is not null;

    /// <summary>The message for the user, the mount first. A camera that did not stop needs none: it ends with the app.</summary>
    /// <param name="problems">What did not end cleanly.</param>
    /// <returns>The text, or null when there is nothing they can act on.</returns>
    public static string? TextFor(ShutdownProblems problems)
    {
        var parts = new List<string>();
        if (problems.HasFlag(ShutdownProblems.Mount))
            parts.Add("The mount may still be moving. Stop it with the hand control or switch off its power.");
        if (problems.HasFlag(ShutdownProblems.Recording)) parts.Add("The last frames of the recording could not be saved.");
        if (problems.HasFlag(ShutdownProblems.Saving)) parts.Add("Your last changes could not be saved.");
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>Ends the session and shows what went wrong. Further calls give the same task.</summary>
    /// <param name="quietly">Show nothing, because nobody can answer; only the first call decides.</param>
    /// <returns>A task that completes when the app may end; it never faults.</returns>
    public Task CloseAsync(bool quietly = false) => closing ??= EndAsync(quietly);

    /// <summary>The closing. Never faults.</summary>
    /// <param name="quietly">Whether to show nothing.</param>
    /// <returns>A task that completes when done.</returns>
    private async Task EndAsync(bool quietly)
    {
        ShutdownProblems problems;
        try { problems = await shutdown(); }
        catch (Exception e) when (e is not OutOfMemoryException) { problems = ShutdownProblems.Mount; } // nobody knows, so warn
        if (quietly || TextFor(problems) is not { } text) return;
        try { await tell(text); }
        catch (Exception e) when (e is not OutOfMemoryException) { } // no window to show it in
    }
}
