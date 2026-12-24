// windows/CollimationBuddy.ViewModels/Panels/GuidanceViewModel.cs
// Purpose:
//   The guidance panel: the screw wizard, the screw instructions and the collimated message.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>What the guidance panel shows.</summary>
public enum GuidancePanel
{
    /// <summary>The offer to calibrate the screws.</summary>
    Uncalibrated,

    /// <summary>The calibration wizard.</summary>
    Calibrating,

    /// <summary>The question whether the calibration still fits.</summary>
    Doubtful,

    /// <summary>Screw instructions.</summary>
    Instructions,

    /// <summary>The scope is collimated.</summary>
    Collimated,
}

/// <summary>One screw to turn.</summary>
public sealed class ScrewStep : ObservableObject
{
    /// <summary>Backs <see cref="Instruction"/>.</summary>
    private ScrewInstruction instruction;

    /// <summary>Creates a step.</summary>
    /// <param name="instruction">The turn.</param>
    internal ScrewStep(ScrewInstruction instruction) => this.instruction = instruction;

    /// <summary>The turn. A new reading changes it while the row stays.</summary>
    public ScrewInstruction Instruction
    {
        get => instruction;
        internal set
        {
            if (value == instruction) return;
            instruction = value;
            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>"Screw A".</summary>
    public string Title => $"Screw {Instruction.Screw.Label()}";

    /// <summary>"Tighten 1/8 turn".</summary>
    public string Text => $"{(Instruction.Tighten ? "Tighten" : "Loosen")} {Instruction.AmountText}";
}

/// <summary>The guidance panel.</summary>
public sealed class GuidanceViewModel : PanelViewModel
{
    /// <summary>Backs <see cref="Steps"/>.</summary>
    private IReadOnlyList<ScrewStep> steps = Array.Empty<ScrewStep>();

    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session.</param>
    public GuidanceViewModel(ScopeSession session)
        : base(session, nameof(ScopeSession.Guidance), nameof(ScopeSession.UsesSimulatedStar), nameof(ScopeSession.AnalysisMode))
    {
        CalibrateCommand = Command(session.StartScrewCalibration);
        KeepCommand = Command(session.KeepScrewCalibration, () => Panel == GuidancePanel.Doubtful);
        DoneCommand = Command(session.ConfirmScrewTurned, () => Phase?.Kind == CalibrationPhaseKind.AwaitingTurn);
        CancelCommand = Command(session.CancelScrewCalibration, () => Phase is not null);
        SwitchToFineCommand = Command(() => session.SetAnalysisMode(AnalysisMode.Fine),
            () => Panel == GuidancePanel.Collimated && Guidance.Mode == AnalysisMode.Coarse);
        ApplyCommand = Add(new RelayCommand<ScrewStep>(
            step => { if (step is not null) session.SimulateScrewTurn(step.Instruction); }, step => step is not null && CanApply));
    }

    /// <summary>Which panel is shown.</summary>
    public GuidancePanel Panel => Phase is not null ? GuidancePanel.Calibrating
        : Guidance.IsCollimated ? GuidancePanel.Collimated
        : Guidance.CalibrationDoubt is not null ? GuidancePanel.Doubtful
        : Guidance.IsCalibrated ? GuidancePanel.Instructions : GuidancePanel.Uncalibrated;

    /// <summary>The panel's title.</summary>
    public string Title => Panel switch
    {
        GuidancePanel.Calibrating => "Calibrating screws",
        GuidancePanel.Collimated => "Collimated",
        GuidancePanel.Doubtful => Guidance.CalibrationDoubt == CalibrationDoubt.GotWorse ? "The reading got worse" : "Has the camera moved?",
        GuidancePanel.Instructions => Guidance.Instructions.Count == 0 ? "Measuring…" : "Adjust the secondary",
        _ => "Screws not calibrated",
    };

    /// <summary>What the wizard asks or does; null outside it.</summary>
    public string? Text => Phase switch
    {
        null => null,
        { Kind: CalibrationPhaseKind.MeasuringBaseline } => "Hold steady while the pattern is measured.",
        { Kind: CalibrationPhaseKind.AwaitingTurn } =>
            $"Tighten screw {Screw?.Label()} by {ScrewInstruction.FormatTurns(Guidance.CalibrationStep)} (clockwise, facing the front).",
        { Kind: CalibrationPhaseKind.MeasuringResponse } => $"Measuring the effect of screw {Screw?.Label()}…",
        { Message: var message } => message,
    };

    /// <summary>The smaller text below, or null.</summary>
    public string? Hint => Panel switch
    {
        GuidancePanel.Calibrating => Phase!.Kind switch
        {
            CalibrationPhaseKind.MeasuringBaseline => "Pick any secondary screw as A. B and C follow clockwise as you face the front of the scope.",
            CalibrationPhaseKind.AwaitingTurn => Session.UsesSimulatedStar
                ? "Simulated star: Done turns the simulated screw."
                : "If the star moves away from the center, recenter it, then tap Done.",
            _ => null,
        },
        GuidancePanel.Collimated => CollimatedHint(Guidance.Mode),
        GuidancePanel.Doubtful => Guidance.CalibrationDoubt == CalibrationDoubt.GotWorse
            ? "If you turned the screw as shown, the calibration no longer fits. The camera may have turned."
            : "The screws were calibrated earlier. If the camera has been taken off or turned since then, the app can name the wrong screw.",
        GuidancePanel.Instructions => Guidance.Instructions.Count == 0 ? null : Advice(Guidance.Instructions),
        _ => Guidance.Mode == AnalysisMode.Coarse
            ? "The arrow points to the thin side of the ring. Calibrate to get screw-by-screw instructions."
            : "The arrow points to the bright side of the rings. Calibrate in Fine mode for instructions.",
    };

    /// <summary>The screw the wizard is about, for the drawing; null when none.</summary>
    public ScrewID? Screw => Phase?.Screw;

    /// <summary>True while the wizard measures (shows progress).</summary>
    public bool IsMeasuring => Phase?.IsMeasuring == true;

    /// <summary>How much of the measurement is done, 0 to 1.</summary>
    public double MeasurementProgress => Guidance.MeasurementProgress;

    /// <summary>True when the wizard failed: <see cref="Text"/> says why and <see cref="CalibrateCommand"/> is "Try Again".</summary>
    public bool HasFailed => Phase?.Kind == CalibrationPhaseKind.Failed;

    /// <summary>The screws to turn, the largest turn first.</summary>
    public IReadOnlyList<ScrewStep> Steps
    {
        get
        {
            IReadOnlyList<ScrewInstruction> now = Panel == GuidancePanel.Instructions ? Guidance.Instructions : Array.Empty<ScrewInstruction>();
            if (steps.Select(s => s.Instruction.Screw).SequenceEqual(now.Select(i => i.Screw)))
                for (int i = 0; i < now.Count; i++) steps[i].Instruction = now[i];
            else steps = now.Select(i => new ScrewStep(i)).ToArray();
            return steps;
        }
    }

    /// <summary>True when the app can turn the screws itself (the simulated star).</summary>
    public bool CanApply => Session.UsesSimulatedStar;

    /// <summary>The text of the button for <see cref="CalibrateCommand"/>.</summary>
    public string CalibrateLabel => HasFailed ? "Try Again" : Panel == GuidancePanel.Doubtful ? "Recalibrate" : "Calibrate";

    /// <summary>The text of the button for <see cref="KeepCommand"/>.</summary>
    public string KeepLabel => Guidance.CalibrationDoubt == CalibrationDoubt.GotWorse ? "Keep Going" : "It Hasn't Moved";

    /// <summary>Starts the wizard, also after a failure.</summary>
    public IRelayCommand CalibrateCommand { get; }

    /// <summary>Goes on with a calibration that may not fit.</summary>
    public IRelayCommand KeepCommand { get; }

    /// <summary>The user has turned the screw.</summary>
    public IRelayCommand DoneCommand { get; }

    /// <summary>Ends the wizard.</summary>
    public IRelayCommand CancelCommand { get; }

    /// <summary>Goes on to Fine mode.</summary>
    public IRelayCommand SwitchToFineCommand { get; }

    /// <summary>Turns a simulated screw as the given step says.</summary>
    public IRelayCommand<ScrewStep> ApplyCommand { get; }

    /// <summary>The session's guidance.</summary>
    private GuidanceState Guidance => Session.Guidance;

    /// <summary>The wizard's step, or null.</summary>
    private CalibrationPhase? Phase => Guidance.CalibrationPhase;

    /// <summary>How to go about the instructions.</summary>
    /// <param name="instructions">The instructions, the largest first; not empty.</param>
    /// <returns>The advice.</returns>
    internal static string Advice(IReadOnlyList<ScrewInstruction> instructions) => Math.Abs(instructions[0].Turns) > 0.5
        ? "That is a big correction: do about half, then check again."
        : "Make the first adjustment, recenter the star if needed, and let the reading settle.";

    /// <summary>What comes after being collimated.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>The text.</returns>
    internal static string CollimatedHint(AnalysisMode mode) => mode == AnalysisMode.Coarse
        ? "For the final touch, focus close to the star and switch to Fine."
        : "The rings are even. You're done.";
}
