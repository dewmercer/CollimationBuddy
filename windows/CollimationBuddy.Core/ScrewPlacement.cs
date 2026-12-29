// windows/CollimationBuddy.Core/ScrewPlacement.cs
// Purpose:
//   Where the three secondary screws belong on the picture, and which of them to mark for turning (port of ScrewPlacement.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>
/// Where the secondary screws are on the picture, seen from the middle of the star. The user shows where screw A is; B and
/// C follow at 120 degrees each. They go clockwise from the front of the telescope. An unmirrored picture shows the
/// telescope from behind, so there they go counterclockwise; a star diagonal mirrors the picture, and they go clockwise
/// again. How a screw's place relates to the way it moves the pattern depends on the telescope, not on how the camera is
/// turned. Once that is known, a new screw calibration also tells where the screws are. Immutable: Swift's mutating
/// functions return a new placement here.
/// </summary>
public sealed record ScrewPlacement
{
    /// <summary>The angle between neighboring screws, in radians.</summary>
    private const double Spacing = 2 * Math.PI / 3;

    /// <summary>Creates a placement that has learned nothing from a calibration yet.</summary>
    /// <param name="angle">The direction of screw A in radians, clockwise from the right. Any finite value.</param>
    /// <param name="isMirrored">Whether the picture is a mirror image.</param>
    public ScrewPlacement(double angle, bool isMirrored)
    {
        Angle = angle;
        IsMirrored = isMirrored;
    }

    /// <summary>Used by the JSON reader, which then sets every property.</summary>
    [JsonConstructor]
    private ScrewPlacement() { }

    /// <summary>The direction of screw A from the star's middle, in radians: 0 is right, and it grows clockwise on the screen.</summary>
    [JsonRequired, JsonInclude]
    public double Angle { get; private init; }

    /// <summary>Whether the picture is a mirror image, as with a star diagonal.</summary>
    [JsonRequired, JsonInclude]
    public bool IsMirrored { get; private init; }

    /// <summary>From a screw's place to the way tightening it moves the pattern in Coarse mode, in radians; null until learned.</summary>
    [JsonInclude]
    public double? CoarseOffset { get; private init; }

    /// <summary>The same in Fine mode.</summary>
    [JsonInclude]
    public double? FineOffset { get; private init; }

    /// <summary>The direction of a screw from the star's middle.</summary>
    /// <param name="screw">The screw.</param>
    /// <returns>The angle in radians, clockwise from the right.</returns>
    public double AngleOf(ScrewID screw) => Angle + Step(screw, IsMirrored);

    /// <summary>Whether a calibration shows that the picture is mirrored.</summary>
    /// <param name="calibration">The calibration.</param>
    /// <returns>The answer, or null when the screws' directions don't go around in one order.</returns>
    public static bool? IsMirroredIn(ScrewCalibration calibration) => calibration.TighteningCoversAllDirections
        ? calibration.Responses[ScrewID.A].Cross(calibration.Responses[ScrewID.B]) > 0 : null;

    /// <summary>Learns how the screws' places relate to a calibration made with the camera as it is now.</summary>
    /// <param name="calibration">The calibration.</param>
    /// <returns>The placement that knows it; one that has forgotten the mode's relation when the calibration contradicts it.</returns>
    public ScrewPlacement Learn(ScrewCalibration calibration)
    {
        double? offset = IsMirroredIn(calibration) == IsMirrored
            ? Mean(calibration.Responses.OrderBy(r => r.Key).Select(r => r.Value.Angle - AngleOf(r.Key))) : null;
        return calibration.Mode == AnalysisMode.Coarse ? this with { CoarseOffset = offset } : this with { FineOffset = offset };
    }

    /// <summary>
    /// Moves the screws to where a new calibration shows them, since the camera may have been turned before it. Without
    /// anything learned for its mode the screws stay, and that is learned now.
    /// </summary>
    /// <param name="calibration">The new calibration.</param>
    /// <returns>The placement that fits it.</returns>
    public ScrewPlacement Follow(ScrewCalibration calibration)
    {
        if (IsMirroredIn(calibration) is not { } mirrored) return this;
        ScrewPlacement p = mirrored == IsMirrored ? this : Mirrored();
        if ((calibration.Mode == AnalysisMode.Coarse ? p.CoarseOffset : p.FineOffset) is not { } offset) return p.Learn(calibration);
        return p with { Angle = Mean(calibration.Responses.OrderBy(r => r.Key).Select(r => r.Value.Angle - offset - Step(r.Key, mirrored))) };
    }

    /// <summary>The same placement for frames turned or mirrored by a further <paramref name="t"/>.</summary>
    /// <param name="t">The further transform.</param>
    /// <returns>The transformed placement.</returns>
    public ScrewPlacement Transformed(VectorTransform t)
    {
        ScrewPlacement p = this with { Angle = t.Apply(new Point2(Math.Cos(Angle), Math.Sin(Angle))).Angle };
        return t.A * t.D - t.B * t.C < 0 ? p.Mirrored() : p;
    }

    /// <summary>What to show on the picture. Nothing when the camera may have moved, because the screws could then be in the wrong places.</summary>
    /// <param name="guidance">The guidance shown now.</param>
    /// <returns>The three screws in order, or none.</returns>
    public IReadOnlyList<ScrewMark> Marks(GuidanceState guidance)
    {
        if (guidance.CalibrationDoubt is not null) return Array.Empty<ScrewMark>();
        // A calibration under way will tell where the screws are now.
        if (guidance.CalibrationPhase is not null && (CoarseOffset ?? FineOffset) is not null) return Array.Empty<ScrewMark>();
        return Enum.GetValues<ScrewID>().Select(screw =>
        {
            var mark = new ScrewMark(screw, AngleOf(screw));
            if (guidance.CalibrationPhase is { } phase)
            {
                return phase.Screw != screw ? mark
                    : mark with { IsActive = true, Turns = phase.Kind == CalibrationPhaseKind.AwaitingTurn ? guidance.CalibrationStep : null };
            }
            if (guidance.IsCollimated) return mark;
            foreach (ScrewInstruction step in guidance.Instructions)
                if (step.Screw == screw) return mark with { IsActive = true, Turns = step.Turns };
            return mark;
        }).ToArray();
    }

    /// <summary>How far from the star's middle the marks go: just outside the ring, or closer when the picture ends before that.</summary>
    /// <param name="star">The star's radius in view units. Valid range: 0 or more.</param>
    /// <param name="room">The distance from the star's middle to the nearest edge of the picture, in view units.</param>
    /// <param name="mark">A mark's radius in view units. Valid range: above 0.</param>
    /// <returns>The distance in view units.</returns>
    public static double MarkDistance(double star, double room, double mark) => Math.Min(star + 2 * mark, Math.Max(room - mark, 2.5 * mark));

    /// <summary>How far sideways from a mark's middle the middle of its text goes, so that the text runs away from the star instead of over the ring.</summary>
    /// <param name="angle">The mark's direction from the star's middle, in radians.</param>
    /// <param name="textWidth">The text's width in view units. Valid range: 0 or more.</param>
    /// <param name="mark">The mark's radius in view units. Valid range: above 0.</param>
    /// <returns>The distance in view units; negative is left.</returns>
    public static double TextShift(double angle, double textWidth, double mark) => Math.Cos(angle) * Math.Max(0, textWidth / 2 - mark);

    /// <summary>The placement that fits the simulated star, whose screws pull the shadow toward themselves.</summary>
    /// <param name="orientation">How the picture is turned and mirrored.</param>
    /// <returns>The placement.</returns>
    public static ScrewPlacement Simulated(ImageOrientation orientation) =>
        new ScrewPlacement(SyntheticFrameSource.SceneSettings.DefaultScrewResponses[ScrewID.A].Angle, true).Transformed(orientation.Transform);

    /// <summary>How far a screw is from screw A.</summary>
    /// <param name="screw">The screw.</param>
    /// <param name="isMirrored">Whether the picture is a mirror image.</param>
    /// <returns>The angle in radians, clockwise on the screen.</returns>
    private static double Step(ScrewID screw, bool isMirrored) => (isMirrored ? 1 : -1) * (int)screw * Spacing;

    /// <summary>The other handedness, in which angles run the other way; screw A stays.</summary>
    /// <returns>The placement.</returns>
    private ScrewPlacement Mirrored() => this with { IsMirrored = !IsMirrored, CoarseOffset = -CoarseOffset, FineOffset = -FineOffset };

    /// <summary>The mean of angles, which may lie on both sides of a full turn.</summary>
    /// <param name="angles">The angles in radians.</param>
    /// <returns>The mean, -pi to pi.</returns>
    private static double Mean(IEnumerable<double> angles) =>
        angles.Aggregate(new Point2(0, 0), (sum, a) => sum + new Point2(Math.Cos(a), Math.Sin(a))).Angle;
}

/// <summary>One screw as it is marked on the picture.</summary>
/// <param name="Screw">The screw.</param>
/// <param name="Angle">Its direction from the star's middle in radians, clockwise from the right.</param>
/// <param name="IsActive">Whether this screw is to be turned, or its turn is being measured.</param>
/// <param name="Turns">How far to turn it, in full turns; positive tightens. Null when there is nothing to turn.</param>
public sealed record ScrewMark(ScrewID Screw, double Angle, bool IsActive = false, double? Turns = null)
{
    /// <summary>"Tighten 1/8 turn", or null when there is nothing to turn.</summary>
    public string? Text => Turns is { } t ? $"{(t > 0 ? "Tighten" : "Loosen")} {ScrewInstruction.FormatTurns(Math.Abs(t))}" : null;
}

/// <summary>What the screws are marked around.</summary>
public static class StarOutline
{
    /// <summary>The outline of the star: the ring, or the measured rings near focus.</summary>
    /// <param name="result">The analysis.</param>
    /// <returns>The outline in pixels, or null when no star was found.</returns>
    public static Circle? Outline(this AnalysisResult result) => result.Coarse?.Outer
        ?? (result.Fine is { } f ? new Circle(f.CoreCenter, f.AnnulusOuter) : null);
}
