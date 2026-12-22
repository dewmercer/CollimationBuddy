// windows/CollimationBuddy.ViewModels.Tests/ClosingGuardTests.cs
// Purpose:
//   Tests of what the app does and says when it closes.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="ClosingGuard"/>.</summary>
public class ClosingGuardTests
{
    /// <summary>Only what the user can act on is said, the mount first.</summary>
    /// <param name="problems">What went wrong.</param>
    /// <param name="expected">The text, or null for none.</param>
    [Theory]
    [InlineData(ShutdownProblems.None, null)]
    [InlineData(ShutdownProblems.Camera, null)]
    [InlineData(ShutdownProblems.Mount, "The mount may still be moving. Stop it with the hand control or switch off its power.")]
    [InlineData(ShutdownProblems.Saving, "Your last changes could not be saved.")]
    [InlineData(ShutdownProblems.Recording, "The last frames of the recording could not be saved.")]
    [InlineData(ShutdownProblems.Mount | ShutdownProblems.Camera | ShutdownProblems.Saving,
        "The mount may still be moving. Stop it with the hand control or switch off its power.\n\nYour last changes could not be saved.")]
    public void SaysWhatTheUserCanActOn(ShutdownProblems problems, string? expected) =>
        Assert.Equal(expected, ClosingGuard.TextFor(problems));

    /// <summary>Closing again while closing waits for the same shutdown, and the message is shown once.</summary>
    [Fact]
    public async Task ShutsDownOnce()
    {
        int shutdowns = 0;
        var told = new List<string>();
        var done = new TaskCompletionSource<ShutdownProblems>();
        var guard = new ClosingGuard(() => { shutdowns++; return done.Task; }, text => { told.Add(text); return Task.CompletedTask; });
        Assert.False(guard.IsClosing);
        Task first = guard.CloseAsync(), second = guard.CloseAsync();
        Assert.True(guard.IsClosing);
        Assert.False(first.IsCompleted);
        done.SetResult(ShutdownProblems.Mount);
        await Task.WhenAll(first, second);
        Assert.Equal(1, shutdowns);
        Assert.Single(told);
    }

    /// <summary>When Windows is ending the session there is nobody to read a message.</summary>
    [Fact]
    public async Task ClosesQuietlyWhenAsked()
    {
        var guard = new ClosingGuard(() => Task.FromResult(ShutdownProblems.Mount), _ => throw new InvalidOperationException("told"));
        await guard.CloseAsync(quietly: true);
    }

    /// <summary>A failing shutdown is treated as a mount that may still move, and neither it nor the message keeps the app open.</summary>
    /// <param name="atOnce">Whether it throws before giving a task.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailuresDoNotKeepTheAppOpen(bool atOnce)
    {
        string? told = null;
        var error = new InvalidOperationException("broken");
        var guard = new ClosingGuard(
            () => atOnce ? throw error : Task.FromException<ShutdownProblems>(error),
            text => { told = text; throw error; });
        await guard.CloseAsync();
        Assert.StartsWith("The mount may still be moving.", told);
    }
}
