// windows/CollimationBuddy.Core.Tests/VoiceCommandGateTests.cs
// Purpose:
//   Tests for VoiceCommandGate.cs: the ported VoiceCommandGateTests.swift cases in virtual time.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="VoiceCommandGate"/>.</summary>
public class VoiceCommandGateTests
{
    /// <summary>The app last spoke long ago.</summary>
    private const double Quiet = -100.0;

    /// <summary>A gate armed for a screw.</summary>
    /// <param name="screw">The screw. Default A.</param>
    /// <param name="at">The time. Default 0.</param>
    /// <returns>The gate.</returns>
    private static VoiceCommandGate Armed(ScrewID screw = ScrewID.A, double at = 0)
    {
        var g = new VoiceCommandGate();
        g.Update(CalibrationPhase.AwaitingTurn(screw), at);
        return g;
    }

    /// <summary>Confirms on "done" while awaiting a turn, once per step.</summary>
    [Fact]
    public void ConfirmsOnDoneWhileAwaitingATurn()
    {
        var g = Armed();
        Assert.True(g.IsListening);
        Assert.False(g.Heard("okay", 2, Quiet));
        Assert.True(g.Heard("okay I'm done", 3, Quiet));
        Assert.False(g.IsListening);
        Assert.False(g.Heard("okay I'm done done", 4, Quiet));
    }

    /// <summary>Listens only while awaiting a turn.</summary>
    [Fact]
    public void ListensOnlyWhileAwaitingATurn()
    {
        var g = new VoiceCommandGate();
        foreach (var phase in new CalibrationPhase?[]
        {
            null, CalibrationPhase.MeasuringBaseline(ScrewID.A), CalibrationPhase.MeasuringResponse(ScrewID.A),
            CalibrationPhase.Failed("x"),
        })
        {
            g.Update(phase, 0);
            Assert.False(g.IsListening);
            Assert.False(g.Heard("done", 5, Quiet));
            g.TranscriptRestarted();
        }
    }

    /// <summary>A "done" too soon after the step is used up.</summary>
    [Fact]
    public void IgnoresDoneSaidTooSoonAfterTheStep()
    {
        var g = Armed(at: 10);
        Assert.False(g.Heard("done", 10.5, Quiet));
        Assert.False(g.Heard("done", 12, Quiet));
        Assert.True(g.Heard("done done", 12.5, Quiet));
    }

    /// <summary>Never confirms on the app's own voice.</summary>
    [Fact]
    public void NeverConfirmsOnItsOwnVoice()
    {
        var g = Armed();
        Assert.False(g.Heard("then say done", 2, double.PositiveInfinity));
        Assert.False(g.Heard("then say done", 3, 2.8));
        Assert.False(g.Heard("then say done", 5, 2.8));
        Assert.True(g.Heard("then say done done", 6, 2.8));
    }

    /// <summary>A new step re-arms the gate.</summary>
    [Fact]
    public void ANewStepRearms()
    {
        var g = Armed(ScrewID.A);
        Assert.True(g.Heard("done", 2, Quiet));
        g.Update(CalibrationPhase.MeasuringResponse(ScrewID.A), 2.1);
        g.Update(CalibrationPhase.AwaitingTurn(ScrewID.B), 5);
        g.TranscriptRestarted();
        Assert.False(g.Heard("done", 5.5, Quiet));
        g.TranscriptRestarted();
        Assert.True(g.Heard("done", 7, Quiet));
    }

    /// <summary>A revised transcript can still confirm.</summary>
    [Fact]
    public void ARevisedTranscriptCanStillConfirm()
    {
        var g = Armed();
        Assert.False(g.Heard("i'm dawn now", 2, Quiet));
        Assert.False(g.Heard("i'm done", 2.2, Quiet));
        Assert.True(g.Heard("i'm done ok done", 2.4, Quiet));
    }

    /// <summary>"Not done" and the like don't confirm; a later "done" does.</summary>
    /// <param name="phrase">What was said.</param>
    [Theory]
    [InlineData("I'm not done")]
    [InlineData("not done")]
    [InlineData("I'm not quite done")]
    [InlineData("it isn't done")]
    [InlineData("it isn\u2019t done")]
    [InlineData("almost done")]
    [InlineData("nearly done")]
    [InlineData("never done")]
    public void NotDoneDoesNotConfirm(string phrase)
    {
        var g = Armed();
        Assert.False(g.Heard(phrase, 2, Quiet));
        Assert.True(g.Heard(phrase + " okay done", 3, Quiet));
    }

    /// <summary>The recognizer reports a sentence word by word.</summary>
    [Fact]
    public void NotDoneDoesNotConfirmWhenItArrivesInPieces()
    {
        var g = Armed();
        Assert.False(g.Heard("I'm not", 2, Quiet));
        Assert.False(g.Heard("I'm not done", 2.3, Quiet));
    }

    /// <summary>Whole words only.</summary>
    [Fact]
    public void MatchesWholeWordsOnly()
    {
        Assert.Equal(new[] { "done", "i'm", "done" }, VoiceCommandGate.Words("Done. I'm DONE!"));
        var g = Armed();
        Assert.False(g.Heard("undone abandoned", 2, Quiet));
        Assert.True(g.Heard("undone abandoned Done.", 3, Quiet));
    }

    /// <summary>"dun" counts too, and an empty transcript is fine.</summary>
    [Fact]
    public void DunCountsAndEmptyTranscriptIsQuiet()
    {
        var g = Armed();
        Assert.False(g.Heard("", 2, Quiet));
        Assert.True(g.Heard("dun", 3, Quiet));
    }
}
