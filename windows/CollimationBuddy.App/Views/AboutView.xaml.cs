// windows/CollimationBuddy.App/Views/AboutView.xaml.cs
// Purpose:
//   The About box.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.App.Themes;
using CollimationBuddy.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>What the app is for, links to its documents and source code, and credit for others' work; shown in a dialog.</summary>
public sealed partial class AboutView : UserControl
{
    /// <summary>Creates the About box.</summary>
    /// <param name="version">The app's name and version, as shown.</param>
    public AboutView(string version)
    {
        InitializeComponent();
        Add(Text(version, "HeadlineText"), Text(AboutContent.Purpose, "BodyText"));

        var links = Card();
        foreach (AboutLink link in AboutContent.Links) links.Children.Add(Link(link.Title, link.Url, link.Title));
        Add(links, Text(AboutContent.OpenSource, "SectionNote"), Text(AboutContent.Copyright, "SectionNote"));
        if (NightTheme.IsNight) Add(Text(AboutContent.NightNote, "SectionNote"));

        Add(Text("Open Source and Other Software", "SectionTitle"));
        foreach (AboutCredit credit in AboutContent.Software) Add(Credit(credit));
        Add(Text("Star Data", "SectionTitle"));
        foreach (AboutCredit credit in AboutContent.Data) Add(Credit(credit));
    }

    /// <summary>Adds elements at the end.</summary>
    /// <param name="elements">The elements.</param>
    private void Add(params UIElement[] elements)
    {
        foreach (UIElement element in elements) Sections.Children.Add(element);
    }

    /// <summary>Shows a credit, with links to its website and license.</summary>
    /// <param name="credit">The credit.</param>
    /// <returns>The element.</returns>
    private static StackPanel Credit(AboutCredit credit)
    {
        var card = Card();
        card.Children.Add(Text(credit.Name, "HeadlineText"));
        card.Children.Add(Text(credit.Use, "BodyText"));
        card.Children.Add(Text(credit.Notice, "SecondaryText"));
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        links.Children.Add(Link("Website", credit.Website, $"{credit.Name} website"));
        if (credit.License is { } license) links.Children.Add(Link(license.Title, license.Url, $"{credit.Name} license: {license.Title}"));
        card.Children.Add(links);
        return card;
    }

    /// <summary>A group of rows.</summary>
    /// <returns>The empty group.</returns>
    private static StackPanel Card() => new() { Style = (Style)Application.Current.Resources["Card"], Spacing = 4 };

    /// <summary>A link that opens in the web browser.</summary>
    /// <param name="title">The text.</param>
    /// <param name="url">The address.</param>
    /// <param name="spoken">What a screen reader says.</param>
    /// <returns>The element.</returns>
    private static HyperlinkButton Link(string title, Uri url, string spoken)
    {
        var link = new HyperlinkButton { Content = title, NavigateUri = url };
        AutomationProperties.SetName(link, spoken);
        return link;
    }

    /// <summary>A text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="style">The name of its style in Theme.xaml.</param>
    /// <returns>The element.</returns>
    private static TextBlock Text(string text, string style) => new()
    {
        Text = text, Style = (Style)Application.Current.Resources[style], IsTextSelectionEnabled = true,
    };
}
