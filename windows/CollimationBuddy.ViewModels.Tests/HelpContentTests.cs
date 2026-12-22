// windows/CollimationBuddy.ViewModels.Tests/HelpContentTests.cs
// Purpose:
//   Tests that the help covers the Apple apps' topics and speaks only of what a PC has.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="HelpContent"/>.</summary>
public class HelpContentTests
{
    /// <summary>Text between two pairs of stars is bold; stars without a partner stay as they are.</summary>
    /// <param name="text">The text.</param>
    /// <param name="expected">The parts, bold ones in brackets, divided by bars.</param>
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a **b** c", "a |[b]| c")]
    [InlineData("**a** and **b**", "[a]| and |[b]")]
    [InlineData("**all**", "[all]")]
    [InlineData("a **b", "a **b")]
    [InlineData("**a** then **b", "[a]| then **b")]
    [InlineData("2 * 3 ****", "2 * 3 ****")]
    [InlineData("", "")]
    public void BoldTextIsFound(string text, string expected) =>
        Assert.Equal(expected, string.Join("|", HelpMarkup.Split(text).Select(r => r.IsBold ? $"[{r.Text}]" : r.Text)));

    /// <summary>No help text shows a stray star.</summary>
    [Fact]
    public void NoTextShowsStars() => Assert.DoesNotContain(
        HelpContent.Topics.SelectMany(t => t.Paragraphs).SelectMany(HelpMarkup.Split), r => r.Text.Contains("**", StringComparison.Ordinal));

    /// <summary>The Apple apps' topics in their order, without the two about remotes and Macs.</summary>
    [Fact]
    public void TopicsMatchTheAppleApps() => Assert.Equal(new[]
    {
        "Getting Started", "Coarse and Fine", "Calibrating the Screws", "Telescope Profiles", "History", "Following the Instructions",
        "Seeing", "Moving the Telescope", "Acknowledgements", "Day Mode and Artificial Stars", "Recording Frames",
    }, HelpContent.Topics.Select(t => t.Title));

    /// <summary>Nothing speaks of devices or features the Windows app does not have.</summary>
    /// <param name="word">A word that must not appear.</param>
    [Theory]
    [InlineData("iPhone")]
    [InlineData("iPad")]
    [InlineData("AirPods")]
    [InlineData("Mac")]
    [InlineData("Finder")]
    [InlineData("phone")]
    [InlineData("remote")]
    [InlineData("Bluetooth")]
    [InlineData("Speak Instructions")]
    [InlineData("speech")]
    [InlineData("Say “Done”")]
    [InlineData("ZWO")]
    [InlineData("Swipe")]
    [InlineData("\\u{")]
    public void NothingForeignIsMentioned(string word) => Assert.All(HelpContent.Topics, t =>
        Assert.All(t.Paragraphs, p => Assert.DoesNotContain(word, p, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Every topic says something, and its bold marks are in pairs.</summary>
    [Fact]
    public void ParagraphsAreWhole() => Assert.All(HelpContent.Topics, t =>
    {
        Assert.NotEmpty(t.Paragraphs);
        Assert.All(t.Paragraphs, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p));
            Assert.Equal(1, p.Split("**").Length % 2);
        });
    });

    /// <summary>The camera panel sends people here about cameras that expose by themselves.</summary>
    [Fact]
    public void AutoOnlyCamerasAreExplained() =>
        Assert.Contains(HelpContent.Topics[0].Paragraphs, p => p.Contains("This camera sets its own exposure"));
}
