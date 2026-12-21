// windows/CollimationBuddy.Core/VoiceCommandGate.cs
// Purpose:
//   Decides when a spoken "done" confirms a screw-calibration turn (port of VoiceCommandGate.swift).
//   A pure state machine with explicit time arguments; speech recognition itself is out of scope.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>
/// Decides when a spoken "done" confirms a screw-calibration turn. The recognizer reports a running
/// transcript of everything heard since it started. The gate counts "done" only when the wizard is
/// waiting for that screw to be turned, the word was said after the step was asked for (plus a moment
/// to start turning), and the app wasn't speaking at the time. Words heard otherwise are consumed, so
/// they can't confirm later. A mutable class (Swift: mutating struct); <see cref="Clone"/> copies it.
/// </summary>
public sealed class VoiceCommandGate
{
    /// <summary>The screw the wizard is waiting on; null when not armed.</summary>
    private ScrewID? armedScrew;

    /// <summary>When the gate was last armed or disarmed by a phase change.</summary>
    private double armedAt;

    /// <summary>Words of the current transcript already accounted for.</summary>
    private int consumedWords;

    /// <summary>Creates a gate.</summary>
    /// <param name="armDelay">Seconds after a step is asked for before "done" counts. Default 1.5.</param>
    /// <param name="speechTail">Seconds after the app stops speaking before what is heard counts. Default 0.8.</param>
    public VoiceCommandGate(double armDelay = 1.5, double speechTail = 0.8)
    {
        ArmDelay = armDelay;
        SpeechTail = speechTail;
    }

    /// <summary>Seconds after a step is asked for before "done" counts (no one turns a screw that fast).</summary>
    public double ArmDelay { get; set; }

    /// <summary>Seconds after the app stops speaking before what is heard counts (echo, recognizer lag).</summary>
    public double SpeechTail { get; set; }

    /// <summary>Whether the microphone should be listening at all.</summary>
    public bool IsListening => armedScrew is not null;

    /// <summary>Tells the gate which screw the wizard is waiting on, from the calibration phase.</summary>
    /// <param name="phase">The phase; only awaiting-turn arms the gate.</param>
    /// <param name="time">Seconds on the caller's monotonic clock.</param>
    public void Update(CalibrationPhase? phase, double time)
    {
        ScrewID? screw = phase is { Kind: CalibrationPhaseKind.AwaitingTurn } ? phase.Screw : null;
        if (screw == armedScrew) return;
        armedScrew = screw;
        armedAt = time;
    }

    /// <summary>The recognizer started a new transcript.</summary>
    public void TranscriptRestarted() => consumedWords = 0;

    /// <summary>Feeds the latest transcript.</summary>
    /// <param name="transcript">Everything heard since the transcript started.</param>
    /// <param name="time">Seconds on the caller's clock.</param>
    /// <param name="speakingUntil">When the app's own speech ended, or <see cref="double.PositiveInfinity"/> while speaking.</param>
    /// <returns>True when it confirms the current turn; the caller then confirms it (the next step re-arms the gate).</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="transcript"/> is null.</exception>
    public bool Heard(string transcript, double time, double speakingUntil)
    {
        var words = Words(transcript);
        // A revised transcript can be shorter; keep the consumed count within it.
        consumedWords = Math.Min(consumedWords, words.Count);
        var fresh = words.Skip(consumedWords);
        consumedWords = words.Count;
        if (armedScrew is null || !(time >= armedAt + ArmDelay) || !(time >= speakingUntil + SpeechTail)) return false;
        if (!fresh.Any(IsDone)) return false;
        armedScrew = null; // one confirmation per step
        return true;
    }

    /// <summary>An independent copy, the equivalent of copying the Swift struct.</summary>
    /// <returns>A gate with the same state.</returns>
    public VoiceCommandGate Clone() => (VoiceCommandGate)MemberwiseClone();

    /// <summary>Splits a transcript into lower-cased words of letters and apostrophes.</summary>
    /// <param name="transcript">The transcript.</param>
    /// <returns>The words, in order; empty for none.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="transcript"/> is null.</exception>
    internal static List<string> Words(string transcript)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (char ch in transcript.ToLowerInvariant())
        {
            if (char.IsLetter(ch) || ch == '\'') { current.Append(ch); continue; }
            if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); }
        }
        if (current.Length > 0) words.Add(current.ToString());
        return words;
    }

    /// <summary>"Done", and close mishearings of it on its own.</summary>
    /// <param name="word">A lower-case word.</param>
    /// <returns>True for "done" and "dun".</returns>
    internal static bool IsDone(string word) => word is "done" or "dun";
}
