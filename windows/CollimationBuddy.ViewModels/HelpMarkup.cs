// windows/CollimationBuddy.ViewModels/HelpMarkup.cs
// Purpose:
//   Finds the bold words in the help text.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.ViewModels;

/// <summary>A piece of text in one weight.</summary>
/// <param name="Text">The text.</param>
/// <param name="IsBold">Whether it is bold.</param>
public readonly record struct HelpRun(string Text, bool IsBold);

/// <summary>Reads the markup of the help text: <c>**bold**</c>, and nothing else.</summary>
public static class HelpMarkup
{
    /// <summary>Splits a paragraph.</summary>
    /// <param name="text">The paragraph.</param>
    /// <returns>Its pieces in order; stars without a partner stay in the text.</returns>
    public static IReadOnlyList<HelpRun> Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var runs = new List<HelpRun>();
        int from = 0;
        while (text.IndexOf("**", from, StringComparison.Ordinal) is >= 0 and var open
            && text.IndexOf("**", open + 2, StringComparison.Ordinal) is var close && close > open + 2)
        {
            if (open > from) runs.Add(new HelpRun(text[from..open], false));
            runs.Add(new HelpRun(text[(open + 2)..close], true));
            from = close + 2;
        }
        if (from < text.Length) runs.Add(new HelpRun(text[from..], false));
        return runs;
    }
}
