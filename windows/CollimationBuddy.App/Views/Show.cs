// windows/CollimationBuddy.App/Views/Show.cs
// Purpose:
//   Small conversions used in the bindings of the views.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>Turns values into visibilities, for bindings.</summary>
public static class Show
{
    /// <summary>
    /// A text that hides its element when there is none; a TextBlock also shows it. A compiled binding does not call a
    /// function when a value becomes null, so a function cannot do this.
    /// </summary>
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Show),
        new PropertyMetadata("", static (element, e) =>
        {
            var text = e.NewValue as string;
            if (element is TextBlock block) block.Text = text ?? "";
            ((UIElement)element).Visibility = If(!string.IsNullOrEmpty(text));
        }));

    /// <summary>Reads <see cref="TextProperty"/>.</summary>
    /// <param name="element">The element.</param>
    /// <returns>The text, or null.</returns>
    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    /// <summary>Sets <see cref="TextProperty"/>.</summary>
    /// <param name="element">The element.</param>
    /// <param name="value">The text, or null.</param>
    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    /// <summary>
    /// Hides an element of a list row that has nothing to show, once it is on screen. Inside a template the text comes
    /// from a classic binding, which does not report a value that is null from the start.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="text">Its text, or null.</param>
    internal static void RowText(object element, string? text) => ((UIElement)element).Visibility = If(!string.IsNullOrEmpty(text));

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
