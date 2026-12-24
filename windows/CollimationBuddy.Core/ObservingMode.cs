// windows/CollimationBuddy.Core/ObservingMode.cs
// Purpose:
//   How the user is observing (night or day) and the texts the UI shows for it (port of ObservingMode.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>
/// How the user is observing. Affects the display, and in later milestones mount behavior
/// (an artificial star is fixed on the ground, so the mount must not track).
/// </summary>
[JsonConverter(typeof(RawValueEnumConverter<ObservingMode>))]
public enum ObservingMode
{
    /// <summary>A real star at night: red display to preserve dark adaptation.</summary>
    Night,

    /// <summary>An artificial star, usually in daylight: normal, high-contrast display.</summary>
    Day,
}

/// <summary>Display texts for <see cref="ObservingMode"/> (the Swift computed properties).</summary>
public static class ObservingModeExtensions
{
    /// <summary>The Swift raw value, used as the identifier.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>"night" or "day".</returns>
    public static string Id(this ObservingMode mode) => mode == ObservingMode.Night ? "night" : "day";

    /// <summary>Short title.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>"Night" or "Day".</returns>
    public static string Title(this ObservingMode mode) => mode == ObservingMode.Night ? "Night" : "Day";

    /// <summary>One-sentence description.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>The summary text.</returns>
    public static string Summary(this ObservingMode mode) => mode == ObservingMode.Night
        ? "Real star at night. Red display preserves your night vision."
        : "Artificial star, usually in daylight. Full-color, high-contrast display.";

    /// <summary>SF Symbols name used on Apple platforms; kept so the same data can drive any UI.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>"moon.stars" or "sun.max".</returns>
    public static string SystemImage(this ObservingMode mode) => mode == ObservingMode.Night ? "moon.stars" : "sun.max";

    /// <summary>The mode that the day/night button switches to.</summary>
    /// <param name="mode">The current mode.</param>
    /// <returns>Day at night, night by day.</returns>
    public static ObservingMode Other(this ObservingMode mode) => mode == ObservingMode.Night ? ObservingMode.Day : ObservingMode.Night;

    /// <summary>What the day/night button does.</summary>
    /// <param name="mode">The current mode.</param>
    /// <returns>"Switch to Day" or "Switch to Night".</returns>
    public static string SwitchTitle(this ObservingMode mode) => $"Switch to {mode.Other().Title()}";
}
