// windows/CollimationBuddy.Core.Tests/AnnouncerTests.cs
// Purpose:
//   Tests for GuidanceAnnouncer.cs: the ported GuidanceAnnouncerTests.swift cases in virtual time,
//   plus the no-instructions case.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="GuidanceAnnouncer"/>.</summary>
public class AnnouncerTests
{
    /// <summary>Guidance for a calibrated scope with the given instructions.</summary>
    /// <param name="instructions">The instructions.</param>
    /// <param name="mode">The mode. Default coarse.</param>
    /// <returns>The state.</returns>
    private static GuidanceState Guiding(ScrewInstruction[] instructions, AnalysisMode mode = AnalysisMode.Coarse) =>
        new() { Mode = mode, IsCalibrated = true, Instructions = instructions };

    /// <summary>B a quarter turn, C loosen a sixteenth.</summary>
    private static readonly ScrewInstruction[] BQuarter =
        { new(ScrewID.B, 0.25), new(ScrewID.C, -0.0625) };

    /// <summary>Feeds the same guidance every half second from <paramref name="from"/> to <paramref name="to"/>.</summary>
    /// <param name="a">The announcer.</param>
    /// <param name="g">The guidance.</param>
    /// <param name="from">First time, seconds.</param>
    /// <param name="to">Last time, seconds.</param>
    /// <param name="starMissing">Star state passed on. Default false.</param>
    /// <returns>What was said, with times.</returns>
    private static List<(double Time, string Text)> Run(GuidanceAnnouncer a, GuidanceState g, double from, double to, bool? starMissing = false)
    {
        var said = new List<(double, string)>();
        for (double t = from; t <= to + 1e-9; t += 0.5)
        {
            var s = a.Update(g, starMissing, t);
            if (s is not null) said.Add((t, s));
        }
        return said;
    }

    /// <summary>An instruction is spoken once it has settled.</summary>
    [Fact]
    public void InstructionIsSpokenOnceItSettles()
    {
        var a = new GuidanceAnnouncer();
        var said = Run(a, Guiding(BQuarter), 0, 10);
        Assert.Equal(new[] { "Screw B, tighten a quarter turn." }, said.Select(s => s.Text));
        Assert.Equal(2, said[0].Time);
    }

    /// <summary>Seeing wobble is quiet; a real change is spoken.</summary>
    [Fact]
    public void SmallWobbleStaysQuietButARealChangeIsSpoken()
    {
        var a = new GuidanceAnnouncer();
        Run(a, Guiding(BQuarter), 0, 3);
        var said = Run(a, Guiding(new[] { new ScrewInstruction(ScrewID.B, 5.0 / 16) }), 3.5, 10);
        Assert.Empty(said);
        said = Run(a, Guiding(new[] { new ScrewInstruction(ScrewID.B, 0.125) }), 10.5, 15);
        Assert.Equal(new[] { "Screw B, tighten an eighth of a turn." }, said.Select(s => s.Text));
        Assert.Equal(12.5, said[0].Time);
        said = Run(a, Guiding(new[] { new ScrewInstruction(ScrewID.B, -0.125) }), 15.5, 20);
        Assert.Equal(new[] { "Screw B, loosen an eighth of a turn." }, said.Select(s => s.Text));
    }

    /// <summary>An instruction that changes every half second is never spoken.</summary>
    [Fact]
    public void FlickeringInstructionIsNotSpokenUntilItHolds()
    {
        var a = new GuidanceAnnouncer();
        var said = new List<string>();
        for (int k = 0; k < 10; k++)
        {
            var screw = k % 2 == 0 ? ScrewID.A : ScrewID.C;
            var s = a.Update(Guiding(new[] { new ScrewInstruction(screw, 0.25) }), false, k * 0.5);
            if (s is not null) said.Add(s);
        }
        Assert.Empty(said);
    }

    /// <summary>An unchanged instruction is repeated twice, then not.</summary>
    [Fact]
    public void UnchangedInstructionIsRepeatedTwiceThenNot()
    {
        var a = new GuidanceAnnouncer();
        var said = Run(a, Guiding(BQuarter), 0, 200);
        Assert.Equal(new[] { 2.0, 32, 62 }, said.Select(s => s.Time));
    }

    /// <summary>A turn over half adds the advice to do half.</summary>
    [Fact]
    public void BigCorrectionAdvisesHalf()
    {
        var a = new GuidanceAnnouncer();
        var said = Run(a, Guiding(new[] { new ScrewInstruction(ScrewID.A, 0.75) }), 0, 3);
        Assert.Equal(
            new[] { "Screw A, tighten three quarters of a turn. That's a big correction. Do about half, then check again." },
            said.Select(s => s.Text));
    }

    /// <summary>The calibration wizard is spoken once per phase.</summary>
    [Fact]
    public void CalibrationWizardIsSpoken()
    {
        var a = new GuidanceAnnouncer();
        var g = new GuidanceState { Mode = AnalysisMode.Coarse, IsCalibrated = false, CalibrationStep = 1.0 / 8 };
        Assert.Null(a.Update(g, false, 0));
        var said = new List<string?>();
        foreach (var phase in new[]
        {
            CalibrationPhase.MeasuringBaseline(ScrewID.A), CalibrationPhase.AwaitingTurn(ScrewID.A),
            CalibrationPhase.MeasuringResponse(ScrewID.A), CalibrationPhase.AwaitingTurn(ScrewID.B),
            CalibrationPhase.MeasuringResponse(ScrewID.B), CalibrationPhase.AwaitingTurn(ScrewID.C),
            CalibrationPhase.MeasuringResponse(ScrewID.C),
        })
        {
            g = g with { CalibrationPhase = phase };
            said.Add(a.Update(g, false, 1));
            Assert.Null(a.Update(g, false, 1.5)); // once per phase
        }
        Assert.Equal(new string?[]
        {
            "Calibrating the screws. Hold steady while the pattern is measured.",
            "Tighten screw A by an eighth of a turn, then tap Done.", null,
            "Tighten screw B by an eighth of a turn, then tap Done.", null,
            "Tighten screw C by an eighth of a turn, then tap Done.", null,
        }, said);
        g = g with { CalibrationPhase = null, IsCalibrated = true };
        Assert.Equal("Calibration complete.", a.Update(g, false, 2));
    }

    /// <summary>When listening, the step asks the user to say Done.</summary>
    [Fact]
    public void ListeningAsksToSayDone()
    {
        var a = new GuidanceAnnouncer { ConfirmsByVoice = true };
        var g = new GuidanceState
        {
            Mode = AnalysisMode.Fine, IsCalibrated = false,
            CalibrationPhase = CalibrationPhase.AwaitingTurn(ScrewID.B), CalibrationStep = 1.0 / 16,
        };
        Assert.Equal("Tighten screw B by a sixteenth of a turn, then say Done.", a.Update(g, false, 0));
    }

    /// <summary>Cancelling the wizard says nothing.</summary>
    [Fact]
    public void CancellingTheWizardSaysNothing()
    {
        var a = new GuidanceAnnouncer();
        var g = new GuidanceState
        {
            Mode = AnalysisMode.Fine, IsCalibrated = false,
            CalibrationPhase = CalibrationPhase.AwaitingTurn(ScrewID.B), CalibrationStep = 1.0 / 16,
        };
        Assert.Equal("Tighten screw B by a sixteenth of a turn, then tap Done.", a.Update(g, false, 0));
        g = g with { CalibrationPhase = null };
        Assert.Null(a.Update(g, false, 1));
    }

    /// <summary>A failed calibration is spoken with its message.</summary>
    [Fact]
    public void FailureIsSpoken()
    {
        var a = new GuidanceAnnouncer();
        var g = new GuidanceState { CalibrationPhase = CalibrationPhase.Failed("Turning screw B made no measurable change.") };
        Assert.Equal("Calibration failed. Turning screw B made no measurable change.", a.Update(g, false, 0));
    }

    /// <summary>Collimated is spoken, and the next drift is spoken afresh.</summary>
    [Fact]
    public void CollimatedIsSpokenAndTheNextDriftIsSpokenAfresh()
    {
        var a = new GuidanceAnnouncer();
        Run(a, Guiding(BQuarter), 0, 5);
        var g = Guiding(Array.Empty<ScrewInstruction>()) with { IsCollimated = true };
        Assert.Equal("Collimated. For the final touch, focus close to the star and switch to Fine mode.", a.Update(g, false, 6));
        Assert.Null(a.Update(g, false, 7));
        var said = Run(a, Guiding(BQuarter), 8, 12);
        Assert.Equal(new[] { "Screw B, tighten a quarter turn." }, said.Select(s => s.Text));

        var fine = new GuidanceAnnouncer();
        var done = new GuidanceState { Mode = AnalysisMode.Fine, IsCalibrated = true, IsCollimated = true };
        Assert.Equal("Collimated. The rings are even.", fine.Update(done, false, 0));
    }

    /// <summary>"Lost the star" only after one was seen, only while guiding, and not for no frames.</summary>
    [Fact]
    public void LostStarIsSpokenOnlyAfterItWasSeenAndWhileGuiding()
    {
        var a = new GuidanceAnnouncer();
        var g = Guiding(Array.Empty<ScrewInstruction>());
        Assert.Empty(Run(a, g, 0, 10, true)); // never had a star
        a.Update(g, false, 10.5);
        var said = Run(a, g, 11, 30, true);
        Assert.Equal(new[] { "Lost the star. Recenter it." }, said.Select(s => s.Text));
        Assert.Equal(15, said[0].Time);

        var b = new GuidanceAnnouncer();
        b.Update(g, false, 0);
        Assert.Empty(Run(b, g, 1, 20, null)); // no frames is not "lost"

        var c = new GuidanceAnnouncer();
        var idle = new GuidanceState { IsCalibrated = false };
        c.Update(idle, false, 0);
        Assert.Empty(Run(c, idle, 1, 20, true)); // nothing to guide
    }

    /// <summary>The instruction is repeated when the star comes back.</summary>
    [Fact]
    public void InstructionIsRepeatedWhenTheStarComesBack()
    {
        var a = new GuidanceAnnouncer();
        Run(a, Guiding(BQuarter), 0, 5); // spoken at 2
        Run(a, Guiding(Array.Empty<ScrewInstruction>()), 5.5, 12, true); // lost at 9.5
        var said = Run(a, Guiding(BQuarter), 12.5, 16);
        Assert.Equal(new[] { "Screw B, tighten a quarter turn." }, said.Select(s => s.Text));
    }

    /// <summary>Changing the mode starts afresh.</summary>
    [Fact]
    public void ChangingModeStartsAfresh()
    {
        var a = new GuidanceAnnouncer();
        Run(a, Guiding(BQuarter), 0, 5);
        var said = Run(a, Guiding(BQuarter, AnalysisMode.Fine), 5.5, 9);
        Assert.Equal(new[] { 7.5 }, said.Select(s => s.Time));
    }

    /// <summary>No instructions, not collimated, not calibrating: nothing is said.</summary>
    [Fact]
    public void Announcer_NoInstructions_SaysNothing()
    {
        var a = new GuidanceAnnouncer();
        Assert.Empty(Run(a, Guiding(Array.Empty<ScrewInstruction>()), 0, 60));
    }

    /// <summary>A clone keeps its own state.</summary>
    [Fact]
    public void Clone_IsIndependent()
    {
        var a = new GuidanceAnnouncer();
        Run(a, Guiding(BQuarter), 0, 2.5); // spoken at 2
        var b = a.Clone();
        b.Tuning.RepeatSeconds = 1;
        Assert.Equal(30, a.Tuning.RepeatSeconds);
        Assert.Empty(Run(a, Guiding(BQuarter), 3, 10));
        Assert.NotEmpty(Run(b, Guiding(BQuarter), 3, 10));
    }

    /// <summary>A doubt about the calibration is spoken once, and the instruction again after it.</summary>
    [Fact]
    public void DoubtsAreSpokenOnce()
    {
        var a = new GuidanceAnnouncer();
        var asking = new GuidanceState { IsCalibrated = true, CalibrationDoubt = CalibrationDoubt.MayHaveMoved };
        Assert.Equal(new[] { "Has the phone or camera moved since you calibrated the screws? Answer on the screen." },
            Run(a, asking, 0, 40).Select(s => s.Text));
        Assert.Equal(new[] { "Screw B, tighten a quarter turn." }, Run(a, Guiding(BQuarter), 40.5, 45).Select(s => s.Text));
        Assert.Equal(new[] { "The reading got worse. If you turned the screw as shown, calibrate the screws again." },
            Run(a, asking with { CalibrationDoubt = CalibrationDoubt.GotWorse }, 45.5, 60).Select(s => s.Text));
        Assert.Equal(new[] { "Screw B, tighten a quarter turn." }, Run(a, Guiding(BQuarter), 60.5, 65).Select(s => s.Text));
    }
}
