// windows/CollimationBuddy.ViewModels.Tests/AboutContentTests.cs
// Purpose:
//   Tests that the About box credits what the app ships and that its links lead somewhere.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CollimationBuddy.ViewModels;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="AboutContent"/>.</summary>
public class AboutContentTests
{
    /// <summary>Where the project's files are on GitHub.</summary>
    private static readonly string FilePrefix = $"{AboutContent.Repository}/blob/main/";

    /// <summary>Every address in the About box.</summary>
    private static IEnumerable<Uri> Urls => AboutContent.Links.Select(l => l.Url)
        .Concat(AboutContent.Software.Concat(AboutContent.Data).SelectMany(c => new[] { c.Website, c.License?.Url }).OfType<Uri>());

    /// <summary>The guide, the privacy policy and the root of the project are linked.</summary>
    [Fact]
    public void TheProjectIsLinked() => Assert.Equal(
        new[] { FilePrefix + "USING.md", FilePrefix + "PRIVACY.md", "https://github.com/dewmercer/CollimationBuddy", FilePrefix + "LICENSE" },
        AboutContent.Links.Select(l => l.Url.ToString()));

    /// <summary>
    /// Links are secure, and those to the project's own files name files that exist. USING.md is left out: it is
    /// written in a pull request of its own.
    /// </summary>
    [Fact]
    public void LinksLeadSomewhere() => Assert.All(Urls, url =>
    {
        Assert.Equal("https", url.Scheme);
        if (url.ToString().StartsWith(FilePrefix, StringComparison.Ordinal) && !url.ToString().EndsWith("/USING.md", StringComparison.Ordinal))
            Assert.True(File.Exists(Path.Combine(Root(), url.ToString()[FilePrefix.Length..])), $"{url} is not in the project");
    });

    /// <summary>Every package the app itself uses is credited, and the Windows App SDK's license is that of the version used.</summary>
    [Fact]
    public void PackagesAreCredited()
    {
        string windows = Path.Combine(Root(), "windows");
        string[] apps = { "App", "Cameras", "Core", "ViewModels" };
        var packages = apps.Select(a => File.ReadAllText(Path.Combine(windows, $"CollimationBuddy.{a}", $"CollimationBuddy.{a}.csproj")))
            .SelectMany(text => Regex.Matches(text, "PackageReference Include=\"([^\"]+)\" Version=\"([^\"]+)\""))
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        Assert.Equal(new[] { "CommunityToolkit.Mvvm", "Microsoft.WindowsAppSDK" }, packages.Keys.Order());
        Assert.Contains(AboutContent.Software, c => c.Use.Contains("CommunityToolkit.Mvvm", StringComparison.Ordinal));
        AboutCredit sdk = Assert.Single(AboutContent.Software, c => c.Name == "Windows App SDK");
        Assert.Contains($"/{packages["Microsoft.WindowsAppSDK"]}/", sdk.License!.Url.ToString());
    }

    /// <summary>The texts shared with the Apple apps are the same there.</summary>
    [Fact]
    public void TextsMatchTheAppleApps()
    {
        string swift = File.ReadAllText(Path.Combine(Root(), "Packages/CollimationKit/Sources/CollimationUI/AboutContent.swift"));
        string[] texts = { AboutContent.Purpose, AboutContent.OpenSource, AboutContent.Copyright };
        Assert.All(texts.Concat(AboutContent.Links.Select(l => l.Title)).Concat(AboutContent.Data.SelectMany(c => new[] { c.Name, c.Use, c.Notice })),
            text => Assert.Contains($"\"{text}\"", swift));
    }

    /// <summary>The root of the project, found from where this file was compiled.</summary>
    /// <param name="here">This file; the compiler fills it in.</param>
    /// <returns>The folder.</returns>
    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
