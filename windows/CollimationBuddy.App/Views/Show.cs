// windows/CollimationBuddy.App/Views/Show.cs
// Purpose:
//   Small conversions used in the bindings of the views.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using Microsoft.UI.Xaml;

namespace CollimationBuddy.App.Views;

/// <summary>Turns values into visibilities, for bindings.</summary>
public static class Show
{
    /// <summary>Shown when there is a text.</summary>
    /// <param name="text">The text, or null.</param>
    /// <returns>The visibility.</returns>
    public static Visibility IfText(string? text) => If(!string.IsNullOrEmpty(text));

    /// <summary>Shown when true.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>The visibility.</returns>
    public static Visibility If(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Shown when false.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>The visibility.</returns>
    public static Visibility Unless(bool condition) => If(!condition);

    /// <summary>The opposite, for enabling a control.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>True when it is false.</returns>
    public static bool Not(bool condition) => !condition;
}
