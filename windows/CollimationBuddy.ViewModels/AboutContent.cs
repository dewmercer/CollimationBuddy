// windows/CollimationBuddy.ViewModels/AboutContent.cs
// Purpose:
//   The texts and links of the About box (port of AboutContent.swift, with the Windows app's own libraries).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.ViewModels;

/// <summary>A web page that the About box points to.</summary>
/// <param name="Title">What the page is, as shown.</param>
/// <param name="Url">Its address.</param>
public sealed record AboutLink(string Title, Uri Url);

/// <summary>Credit for software or data that somebody else made.</summary>
/// <param name="Name">The name of the software or data.</param>
/// <param name="Use">What the app uses it for.</param>
/// <param name="Notice">The copyright notice, or the source to cite.</param>
/// <param name="Website">The maker's page about it.</param>
/// <param name="License">The name and text of its license, or null when there is none to show.</param>
public sealed record AboutCredit(string Name, string Use, string Notice, Uri Website, AboutLink? License);

/// <summary>What the About box says.</summary>
public static class AboutContent
{
    /// <summary>The root of the project on GitHub.</summary>
    public static Uri Repository { get; } = new("https://github.com/dewmercer/CollimationBuddy");

    /// <summary>What the app is for.</summary>
    public static string Purpose => "Collimation Buddy helps you collimate a Schmidt-Cassegrain telescope. It watches a defocused star through a camera, measures how far off the telescope is, and tells you which screw to turn, which way and how far.";

    /// <summary>That the project is open source.</summary>
    public static string OpenSource => "Collimation Buddy is open source, under the MIT License. You are welcome to read the code, report problems and contribute.";

    /// <summary>Whose work the app is.</summary>
    public static string Copyright => "Copyright (c) 2026 David Mercer";

    /// <summary>What to know before opening a link at night.</summary>
    public static string NightNote => "Links open in the web browser, which is not red.";

    /// <summary>The app's documents and source code.</summary>
    public static IReadOnlyList<AboutLink> Links { get; } = new AboutLink[]
    {
        new("User Guide", ProjectFile("USING.md")),
        new("Privacy Policy", ProjectFile("PRIVACY.md")),
        new("Source Code on GitHub", Repository),
        new("License", ProjectFile("LICENSE")),
    };

    /// <summary>Software in the Windows app that others made.</summary>
    public static IReadOnlyList<AboutCredit> Software { get; } = new AboutCredit[]
    {
        new(".NET", "Runs the app.", "Copyright (c) .NET Foundation and Contributors. All rights reserved.",
            new("https://github.com/dotnet/runtime"),
            new("MIT License", new("https://github.com/dotnet/runtime/blob/main/LICENSE.TXT"))),
        new(".NET Community Toolkit", "Connects the app's screens to its workings (CommunityToolkit.Mvvm).",
            "Copyright (c) .NET Foundation and Contributors. All rights reserved.",
            new("https://github.com/CommunityToolkit/dotnet"),
            new("MIT License", new("https://github.com/CommunityToolkit/dotnet/blob/main/License.md"))),
        new("Windows App SDK", "Draws the app's windows and controls.", "Copyright (c) Microsoft Corporation. All rights reserved.",
            new("https://github.com/microsoft/WindowsAppSDK"),
            new("Microsoft Software License Terms", new("https://www.nuget.org/packages/Microsoft.WindowsAppSDK/1.8.260921001/License"))),
        new("ZWO ASI Camera SDK", "Drives ZWO cameras. Its license is also in the app's Licenses folder.",
            "Copyright (c) 2015, ZWO Company. All rights reserved.", new("https://www.zwoastro.com"),
            new("MIT License", ProjectFile("Vendor/ZWO/LICENSE.txt"))),
    };

    /// <summary>Data that others made.</summary>
    public static IReadOnlyList<AboutCredit> Data { get; } = new AboutCredit[]
    {
        new("Hipparcos Catalogue",
            "The positions and brightness of the stars in Find a Star to Collimate On, obtained through the VizieR service of the CDS, Strasbourg, France.",
            "ESA, 1997, The Hipparcos and Tycho Catalogues, ESA SP-1200", new("https://www.cosmos.esa.int/web/hipparcos"), null),
    };

    /// <summary>The page of a file in the project.</summary>
    /// <param name="path">The file's path from the root of the project, with no spaces.</param>
    /// <returns>The address of its newest version on GitHub.</returns>
    private static Uri ProjectFile(string path) => new($"{Repository}/blob/main/{path}");
}
