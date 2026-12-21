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
