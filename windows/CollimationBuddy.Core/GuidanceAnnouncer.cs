// windows/CollimationBuddy.Core/GuidanceAnnouncer.cs
// Purpose:
//   Decides what to say aloud as guidance changes (port of GuidanceAnnouncer.swift). A pure state
//   machine with explicit time arguments: no speech, audio or timers.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>
/// Decides what to say aloud as guidance changes, so the user can listen from the front of the
/// telescope instead of watching a screen. Call <see cref="Update"/> whenever the guidance changes and
/// a couple of times a second in between; it returns a phrase when one is due.
/// Instructions are recomputed every frame and their amounts wobble with seeing, so one is spoken only
/// after it has held for <see cref="TuningValues.SettleSeconds"/>, and a new one only when the screw,
/// the direction or the amount (beyond a small tolerance) changes. Only the first, largest turn is
/// spoken. A mutable class (Swift: mutating struct); <see cref="Clone"/> copies it.
/// </summary>
public sealed class GuidanceAnnouncer
{
    /// <summary>The instruction last seen or spoken, with the time it was first seen or spoken.</summary>
    /// <param name="Screw">The screw.</param>
    /// <param name="Tighten">True to tighten, false to loosen.</param>
    /// <param name="Sixteenths">The amount in sixteenths of a turn; 1 or more.</param>
    /// <param name="Time">Seconds on the caller's monotonic clock.</param>
    private readonly record struct Heard(ScrewID Screw, bool Tighten, int Sixteenths, double Time)
    {
        /// <summary>Whether another instruction counts as the same one.</summary>
        /// <param name="other">The other instruction; its amount sets the tolerance.</param>
        /// <returns>True for the same screw and direction and an amount within the tolerance.</returns>
        public bool Matches(Heard other) =>
            Screw == other.Screw && Tighten == other.Tighten
            && Math.Abs((long)Sixteenths - other.Sixteenths) <= Tolerance(other.Sixteenths);
    }

    /// <summary>Timing knobs (Swift's <c>Tuning</c>); a record so it copies by value.</summary>
    public sealed record TuningValues
    {
        /// <summary>An instruction must hold this long before it is spoken. Seconds, default 2.</summary>
        public double SettleSeconds { get; set; } = 2.0;

        /// <summary>An unchanged instruction is said again after this long. Seconds, default 30.</summary>
        public double RepeatSeconds { get; set; } = 30.0;

        /// <summary>At most this many repeats, then not until it changes. Default 2.</summary>
        public int MaxRepeats { get; set; } = 2;

        /// <summary>"Lost the star" after it has been missing this long. Seconds, default 4.</summary>
        public double StarLostSeconds { get; set; } = 4.0;
    }

    /// <summary>Whether a first update has been seen.</summary>
    private bool started;

    /// <summary>The analysis mode of the last update.</summary>
    private AnalysisMode mode = AnalysisMode.Coarse;

    /// <summary>The calibration phase of the last update.</summary>
    private CalibrationPhase? phase;

    /// <summary>The doubt about the calibration in the last update.</summary>
    private CalibrationDoubt? doubt;

    /// <summary>Whether the last update was collimated.</summary>
    private bool collimated;

    /// <summary>The instruction currently on screen, and since when.</summary>
    private Heard? candidate;

    /// <summary>The instruction last spoken, and when.</summary>
    private Heard? spoken;

    /// <summary>How many times the spoken instruction was repeated.</summary>
    private int repeats;

    /// <summary>Whether a star has ever been seen.</summary>
    private bool seenStar;

    /// <summary>Since when the star has been missing; null while present.</summary>
    private double? starMissingSince;

    /// <summary>Whether "lost the star" was said for the current absence.</summary>
    private bool starLostSaid;

    /// <summary>Creates an announcer.</summary>
    /// <param name="tuning">Timing knobs; copied. Null for the defaults.</param>
    public GuidanceAnnouncer(TuningValues? tuning = null)
    {
        Tuning = tuning is null ? new TuningValues() : tuning with { };
    }

    /// <summary>The timing knobs.</summary>
    public TuningValues Tuning { get; set; }

    /// <summary>The device is listening for a spoken "done", so calibration steps ask for it.</summary>
    public bool ConfirmsByVoice { get; set; }

    /// <summary>Spoken amounts within this many sixteenths count as the same instruction.</summary>
    /// <param name="sixteenths">The amount in sixteenths.</param>
    /// <returns>A quarter of the amount rounded to the nearest whole (halves away from zero), at least 1.</returns>
    internal static int Tolerance(int sixteenths) =>
        Math.Max(1, (int)Math.Round(sixteenths * 0.25, MidpointRounding.AwayFromZero));

    /// <summary>Feeds the current guidance.</summary>
    /// <param name="g">The guidance.</param>
    /// <param name="starMissing">True when the latest frame has no star, null when there are no frames.</param>
    /// <param name="time">Seconds on any monotonic clock.</param>
    /// <returns>A phrase to speak now, or null.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="g"/> is null.</exception>
    public string? Update(GuidanceState g, bool? starMissing, double time)
    {
        ArgumentNullException.ThrowIfNull(g);
        if (!started || g.Mode != mode)
        {
            // First look, or a different mode (calibrations and readings are per mode).
            started = true;
            mode = g.Mode;
            phase = null;
            doubt = null;
            collimated = false;
            ForgetInstruction();
            starMissingSince = null;
            starLostSaid = false;
        }
        return PhaseChange(g) ?? CollimationChange(g) ?? DoubtChange(g) ?? StarCheck(g, starMissing, time) ?? Instruction(g, time);
    }

    /// <summary>An independent copy, the equivalent of copying the Swift struct.</summary>
    /// <returns>An announcer with the same state and tuning.</returns>
    public GuidanceAnnouncer Clone()
    {
        var copy = (GuidanceAnnouncer)MemberwiseClone();
        copy.Tuning = Tuning with { };
        return copy;
    }

    /// <summary>Forgets the instruction on screen and the one spoken.</summary>
    private void ForgetInstruction()
    {
        candidate = null;
        spoken = null;
        repeats = 0;
    }

    /// <summary>Speaks calibration wizard changes.</summary>
    /// <param name="g">The guidance.</param>
    /// <returns>A phrase, or null when the phase did not change or has nothing to say.</returns>
    private string? PhaseChange(GuidanceState g)
    {
        if (Equals(g.CalibrationPhase, phase)) return null;
        var previous = phase;
        phase = g.CalibrationPhase;
        ForgetInstruction();
        if (g.CalibrationPhase is null)
        {
            // The wizard ended: finished after measuring the last screw, or cancelled.
            return previous is { Kind: CalibrationPhaseKind.MeasuringResponse, Screw: ScrewID.C } && g.IsCalibrated
                ? "Calibration complete."
                : null;
        }
        return g.CalibrationPhase.Kind switch
        {
            CalibrationPhaseKind.MeasuringBaseline => "Calibrating the screws. Hold steady while the pattern is measured.",
            CalibrationPhaseKind.AwaitingTurn =>
                $"Tighten screw {g.CalibrationPhase.Screw!.Value.Label()} by {ScrewInstruction.SpokenTurns(g.CalibrationStep)}, then {(ConfirmsByVoice ? "say" : "tap")} Done.",
            CalibrationPhaseKind.Failed => $"Calibration failed. {g.CalibrationPhase.Message}",
            _ => null,
        };
    }

    /// <summary>Speaks when the scope becomes collimated.</summary>
    /// <param name="g">The guidance.</param>
    /// <returns>A phrase, or null.</returns>
    private string? CollimationChange(GuidanceState g)
    {
        if (g.IsCollimated == collimated) return null;
        collimated = g.IsCollimated;
        if (!g.IsCollimated || g.CalibrationPhase is not null) return null;
        ForgetInstruction(); // if it drifts off again, say the next instruction afresh
        return g.Mode == AnalysisMode.Coarse
            ? "Collimated. For the final touch, focus close to the star and switch to Fine mode."
            : "Collimated. The rings are even.";
    }

    /// <summary>Speaks when the calibration may no longer fit.</summary>
    /// <param name="g">The guidance.</param>
    /// <returns>A phrase, or null.</returns>
    private string? DoubtChange(GuidanceState g)
    {
        if (g.CalibrationDoubt == doubt) return null;
        doubt = g.CalibrationDoubt;
        ForgetInstruction(); // say the instruction afresh when it comes back
        return doubt switch
        {
            CalibrationDoubt.MayHaveMoved => "Has the phone or camera moved since you calibrated the screws? Answer on the screen.",
            CalibrationDoubt.GotWorse => "The reading got worse. If you turned the screw as shown, calibrate the screws again.",
            _ => null,
        };
    }

    /// <summary>Speaks when the star has been lost for long enough.</summary>
    /// <param name="g">The guidance.</param>
    /// <param name="starMissing">True when the latest frame has no star, null when there are no frames.</param>
    /// <param name="time">Seconds on the caller's clock.</param>
    /// <returns>A phrase, or null.</returns>
    private string? StarCheck(GuidanceState g, bool? starMissing, double time)
    {
        if (starMissing is not bool missing)
        {
            starMissingSince = null;
            return null;
        }
        if (!missing)
        {
            seenStar = true;
            starMissingSince = null;
            starLostSaid = false;
            return null;
        }
        if (!seenStar) return null; // not found yet: nothing was lost
        double since = starMissingSince ?? time;
        starMissingSince = since;
        bool guiding = g.CalibrationPhase is not null || (g.IsCalibrated && !g.IsCollimated);
        if (!guiding || starLostSaid || time - since < Tuning.StarLostSeconds) return null;
        starLostSaid = true;
        ForgetInstruction(); // repeat the instruction once the star is back
        return "Lost the star. Recenter it.";
    }

    /// <summary>Speaks the first instruction once it has settled.</summary>
    /// <param name="g">The guidance.</param>
    /// <param name="time">Seconds on the caller's clock.</param>
    /// <returns>A phrase, or null.</returns>
    private string? Instruction(GuidanceState g, double time)
    {
        if (g.CalibrationPhase is not null || g.IsCollimated || starLostSaid || g.Instructions.Count == 0)
        {
            candidate = null;
            return null;
        }
        var first = g.Instructions[0];
        // Deviation from Swift, which traps on NaN or huge turns: those clamp to the 1..int.MaxValue range.
        double scaled = Math.Round(Math.Abs(first.Turns) * 16, MidpointRounding.AwayFromZero);
        int sixteenths = double.IsNaN(scaled) ? 1 : (int)Math.Clamp(scaled, 1, int.MaxValue);
        var now = new Heard(first.Screw, first.Tighten, sixteenths, time);
        if (!(candidate is { } existing && now.Matches(existing))) candidate = now;
        if (time - candidate!.Value.Time < Tuning.SettleSeconds) return null;
        if (spoken is { } s && now.Matches(s))
        {
            if (repeats >= Tuning.MaxRepeats || time - s.Time < Tuning.RepeatSeconds) return null;
            repeats++;
        }
        else
        {
            repeats = 0;
        }
        spoken = now;
        return Phrase(first);
    }

    /// <summary>The words for one instruction.</summary>
    /// <param name="step">The instruction.</param>
    /// <returns>For example "Screw B, tighten a quarter turn."; a turn over half adds advice to do about half.</returns>
    internal static string Phrase(ScrewInstruction step)
    {
        string s = $"Screw {step.Screw.Label()}, {(step.Tighten ? "tighten" : "loosen")} {ScrewInstruction.SpokenTurns(step.Turns)}.";
        if (Math.Abs(step.Turns) > 0.5) s += " That's a big correction. Do about half, then check again.";
        return s;
    }
}
