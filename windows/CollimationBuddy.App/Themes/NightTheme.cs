// windows/CollimationBuddy.App/Themes/NightTheme.cs
// Purpose:
//   Makes the night theme: every color of the day theme as a shade of red.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CollimationBuddy.App.Themes;

/// <summary>
/// The app is always dark, so WinUI's light theme is never shown. Its place holds the night theme: a copy of the dark
/// one in red. Switching an element between Dark and Light then switches everything in it, templates included, and no
/// control can be forgotten.
/// </summary>
internal static class NightTheme
{
    /// <summary>The theme shown by day.</summary>
    private const ElementTheme DayElementTheme = ElementTheme.Dark;

    /// <summary>The theme shown at night.</summary>
    private const ElementTheme NightElementTheme = ElementTheme.Light;

    /// <summary>The theme of the app now; dialogs and tooltips ask for it.</summary>
    public static ElementTheme Current { get; private set; } = DayElementTheme;

    /// <summary>Whether the night theme is shown.</summary>
    public static bool IsNight => Current == NightElementTheme;

    /// <summary>Raised when the theme has changed.</summary>
    public static event Action? Changed;

    /// <summary>Makes the night theme. Call once, before the first window.</summary>
    /// <param name="app">The app's resources.</param>
    public static void Install(ResourceDictionary app)
    {
        var night = new ResourceDictionary();
        foreach (ResourceDictionary source in app.MergedDictionaries)
        {
            if (!source.ThemeDictionaries.TryGetValue("Default", out object? found) || found is not ResourceDictionary day) continue;
            foreach (object key in day.Keys)
                if (Tinted(day[key]) is { } value) night[key] = value;
        }

        // A filled button is a large light: at night buttons are outlines.
        var clear = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        SolidColorBrush bright = Brush(255), dim = Brush(110);
        foreach (string kind in new[] { "Button", "RepeatButton", "AccentButton" })
        {
            foreach (string state in new[] { "", "PointerOver", "Pressed", "Disabled" })
            {
                night[$"{kind}Background{state}"] = state is "PointerOver" or "Pressed" ? Brush(60) : clear;
                night[$"{kind}Foreground{state}"] = state == "Disabled" ? dim : bright;
                night[$"{kind}BorderBrush{state}"] = state == "Disabled" ? dim : kind == "AccentButton" ? bright : Brush(170);
            }
        }
        var themes = new ResourceDictionary();
        themes.ThemeDictionaries["Light"] = night;
        // A dictionary without the theme asked for answers from another one, so these must exist to stay out of the way.
        themes.ThemeDictionaries["Dark"] = new ResourceDictionary();
        themes.ThemeDictionaries["HighContrast"] = new ResourceDictionary();
        app.MergedDictionaries.Add(themes);
    }

    /// <summary>Changes the theme.</summary>
    /// <param name="night">Whether it is night.</param>
    public static void Set(bool night)
    {
        ElementTheme theme = night ? NightElementTheme : DayElementTheme;
        if (theme == Current) return;
        Current = theme;
        Changed?.Invoke();
    }

    /// <summary>The color to draw with now.</summary>
    /// <param name="day">The day color.</param>
    /// <returns>That color, or its night shade.</returns>
    public static Color Now(Rgba day)
    {
        Rgba c = IsNight ? NightPalette.Tint(day) : day;
        return Color.FromArgb(c.A, c.R, c.G, c.B);
    }

    /// <summary>The night version of a theme resource.</summary>
    /// <param name="value">The day resource.</param>
    /// <returns>The night one, or null for a resource without a color.</returns>
    private static object? Tinted(object value) => value switch
    {
        Color c => Tint(c),
        SolidColorBrush b => new SolidColorBrush(Tint(b.Color)) { Opacity = b.Opacity },
        // See-through blur would let other windows' light in, so these become solid.
        AcrylicBrush b => new SolidColorBrush(Tint(b.FallbackColor)),
        LinearGradientBrush b => Tinted(b),
        _ => null,
    };

    /// <summary>The night version of a gradient.</summary>
    /// <param name="day">The day gradient.</param>
    /// <returns>The same gradient in red.</returns>
    private static LinearGradientBrush Tinted(LinearGradientBrush day)
    {
        var night = new LinearGradientBrush
        {
            StartPoint = day.StartPoint, EndPoint = day.EndPoint, MappingMode = day.MappingMode, SpreadMethod = day.SpreadMethod,
            Opacity = day.Opacity, RelativeTransform = day.RelativeTransform,
        };
        foreach (GradientStop stop in day.GradientStops) night.GradientStops.Add(new GradientStop { Offset = stop.Offset, Color = Tint(stop.Color) });
        return night;
    }

    /// <summary>The night shade of a color.</summary>
    /// <param name="day">The day color.</param>
    /// <returns>The night color.</returns>
    private static Color Tint(Color day)
    {
        Rgba c = NightPalette.Tint(new Rgba(day.R, day.G, day.B, day.A));
        return Color.FromArgb(c.A, c.R, c.G, c.B);
    }

    /// <summary>A red brush.</summary>
    /// <param name="red">Its brightness.</param>
    /// <returns>The brush.</returns>
    private static SolidColorBrush Brush(byte red) => new(Tint(Color.FromArgb(255, red, red, red)));
}
