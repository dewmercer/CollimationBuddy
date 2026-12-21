// windows/CollimationBuddy.Core.Tests/StarRendererTests.cs
// Purpose:
//   Tests for SplitMix64 and StarRenderer: the Swift generator sequences and rendered frames in
//   Parity/starrender, the settings defaults and value semantics, and inputs Swift would trap on.
//   Also holds ImageParity, the image comparison every render-parity test uses.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json;
using CollimationBuddy.Core;
using Xunit.Abstractions;

namespace CollimationBuddy.Core.Tests;

/// <summary>
/// The image parity rule of the plan: on macOS (where .NET and Swift call the same libm) a C# render must equal the
/// Swift frame byte for byte; elsewhere at most 0.1% of the pixels may differ, each by at most one level.
/// </summary>
internal static class ImageParity
{
    /// <summary>Largest share of pixels allowed to differ off macOS (0.1%).</summary>
    public const double AllowedFraction = 0.001;

    /// <summary>Largest per-pixel difference allowed off macOS, levels.</summary>
    public const int AllowedLevels = 1;

    /// <summary>Compares a C# render with the Swift frame under the image parity rule.</summary>
    /// <param name="name">Case name for messages.</param>
    /// <param name="expected">The Swift frame.</param>
    /// <param name="actual">The C# frame.</param>
    /// <param name="output">Receives the largest pixel difference and the number of differing pixels.</param>
    /// <returns>The largest per-pixel difference, 0 to 255.</returns>
    public static int AssertMatches(string name, LumaImage expected, LumaImage actual, ITestOutputHelper? output = null)
    {
        Assert.True(expected.Width == actual.Width && expected.Height == actual.Height,
            $"{name}: size {actual.Width}x{actual.Height}, Swift {expected.Width}x{expected.Height}");
        int maxDiff = 0, differing = 0;
        for (int i = 0; i < expected.Pixels.Length; i++)
        {
            int d = Math.Abs(expected.Pixels[i] - actual.Pixels[i]);
            if (d == 0) continue;
            differing++;
            maxDiff = Math.Max(maxDiff, d);
        }
        output?.WriteLine($"RENDER {name}: max pixel difference {maxDiff}, {differing} of {expected.Pixels.Length} pixels differ");
        if (OperatingSystem.IsMacOS())
        {
            Assert.True(differing == 0, $"{name}: {differing} pixels differ (max {maxDiff}); macOS must match exactly");
        }
        else
        {
            Assert.True(maxDiff <= AllowedLevels, $"{name}: a pixel differs by {maxDiff} levels");
            Assert.True(differing <= AllowedFraction * expected.Pixels.Length, $"{name}: {differing} pixels differ");
        }
        return maxDiff;
    }
}

/// <summary>Tests for <see cref="SplitMix64"/> and <see cref="StarRenderer"/>.</summary>
public class StarRendererTests
{
    /// <summary>Absolute part of the double tolerance.</summary>
    private const double AbsTolerance = 1e-6;

    /// <summary>Relative part of the double tolerance.</summary>
    private const double RelTolerance = 1e-9;

    /// <summary>Fixture folder, copied next to the test assembly by the csproj.</summary>
    internal static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "Parity", "starrender");

    /// <summary>Receives the largest pixel difference of each case.</summary>
    private readonly ITestOutputHelper output;

    /// <summary>Creates the test class.</summary>
    /// <param name="output">xUnit output.</param>
    public StarRendererTests(ITestOutputHelper output) => this.output = output;

    /// <summary>Reads one case file.</summary>
    /// <param name="id">The case id.</param>
    /// <returns>The parsed JSON (the caller disposes it).</returns>
    internal static JsonDocument Case(string id) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Dir, id + ".json")));

    /// <summary>The case ids in index.json whose kind is one of <paramref name="kinds"/>.</summary>
    /// <param name="kinds">The kinds wanted.</param>
    /// <returns>The ids, in index order.</returns>
    internal static List<string> Ids(params string[] kinds)
    {
        var all = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(Dir, "index.json"))) ?? new();
        return all.Where(id =>
        {
            using var doc = Case(id);
            return kinds.Contains(doc.RootElement.GetProperty("kind").GetString());
        }).ToList();
    }

    /// <summary>The split-mix case ids as theory data.</summary>
    public static IEnumerable<object[]> SplitMixIds => Ids("splitmix").Select(id => new object[] { id });

    /// <summary>The render case ids as theory data.</summary>
    public static IEnumerable<object[]> RenderIds => Ids("defocused", "nearFocus").Select(id => new object[] { id });

    /// <summary>Reads a point written by Swift's Codable Point2.</summary>
    /// <param name="e">The JSON object with x and y.</param>
    /// <returns>The point.</returns>
    internal static Point2 ReadPoint(JsonElement e) => new(e.GetProperty("x").GetDouble(), e.GetProperty("y").GetDouble());

    /// <summary>Reads a UInt64 written as a decimal string.</summary>
    /// <param name="e">The JSON string.</param>
    /// <returns>The value.</returns>
    private static ulong ReadUInt64(JsonElement e) => ulong.Parse(e.GetString()!, CultureInfo.InvariantCulture);

    /// <summary>Asserts a double within the parity tolerance.</summary>
    /// <param name="expected">The Swift value.</param>
    /// <param name="actual">The C# value.</param>
    /// <param name="what">Name for the message.</param>
    private static void Near(double expected, double actual, string what) =>
        Assert.True(Math.Abs(expected - actual) <= AbsTolerance + RelTolerance * Math.Abs(expected), $"{what}: expected {expected:R} but was {actual:R}");

    /// <summary>Every fixture kind is present: the index never lists zero cases.</summary>
    [Fact]
    public void FixturesArePresent()
    {
        Assert.True(Ids("splitmix").Count >= 5);
        Assert.True(Ids("defocused").Count >= 8);
        Assert.True(Ids("nearFocus").Count >= 4);
        Assert.True(Ids("synthetic").Count >= 3);
    }

    /// <summary>The first five Next and NextGaussian values for seed 1 equal Swift's.</summary>
    [Fact]
    public void SplitMix64_FirstValues_MatchSwift()
    {
        using var doc = Case("splitmix-1");
        var root = doc.RootElement;
        var a = new SplitMix64(1);
        var b = new SplitMix64(1);
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(ReadUInt64(root.GetProperty("next")[i]), a.Next());
            Near(root.GetProperty("gaussian")[i].GetDouble(), b.NextGaussian(), $"gaussian[{i}]");
        }
    }

    /// <summary>Every recorded sequence: Next and the unit doubles exactly, Gaussians within tolerance.</summary>
    /// <param name="id">The case id.</param>
    [Theory]
    [MemberData(nameof(SplitMixIds))]
    public void SplitMix64_MatchesSwift(string id)
    {
        using var doc = Case(id);
        var root = doc.RootElement;
        ulong seed = ReadUInt64(root.GetProperty("seed"));
        var a = new SplitMix64(seed);
        foreach (var e in root.GetProperty("next").EnumerateArray()) Assert.Equal(ReadUInt64(e), a.Next());
        var b = new SplitMix64(seed);
        foreach (var e in root.GetProperty("uniform").EnumerateArray()) Assert.Equal(e.GetDouble(), b.NextDouble());
        var c = new SplitMix64(seed);
        int k = 0;
        foreach (var e in root.GetProperty("gaussian").EnumerateArray()) Near(e.GetDouble(), c.NextGaussian(), $"{id} gaussian[{k++}]");
    }

    /// <summary>A clone continues the same sequence without moving the original.</summary>
    [Fact]
    public void SplitMix64_CloneIsIndependent()
    {
        var a = new SplitMix64(9);
        a.Next();
        var b = a.Clone();
        ulong fromB = b.Next();
        b.Next();
        Assert.Equal(fromB, a.Next());
    }

    /// <summary>Builds Defocused settings from a fixture.</summary>
    /// <param name="e">The settings object.</param>
    /// <returns>The settings.</returns>
    internal static StarRenderer.Defocused ReadDefocused(JsonElement e) => new()
    {
        Width = e.GetProperty("width").GetInt32(),
        Height = e.GetProperty("height").GetInt32(),
        Center = ReadPoint(e.GetProperty("center")),
        OuterRadius = e.GetProperty("outerRadius").GetDouble(),
        InnerRadius = e.GetProperty("innerRadius").GetDouble(),
        ShadowOffset = ReadPoint(e.GetProperty("shadowOffset")),
        Background = e.GetProperty("background").GetDouble(),
        Brightness = e.GetProperty("brightness").GetDouble(),
        EdgeWidth = e.GetProperty("edgeWidth").GetDouble(),
        ThinSideBrightening = e.GetProperty("thinSideBrightening").GetDouble(),
        Noise = e.GetProperty("noise").GetDouble(),
        Seed = ReadUInt64(e.GetProperty("seed")),
    };

    /// <summary>Builds NearFocus settings from a fixture.</summary>
    /// <param name="e">The settings object.</param>
    /// <returns>The settings.</returns>
    private static StarRenderer.NearFocus ReadNearFocus(JsonElement e) => new()
    {
        Width = e.GetProperty("width").GetInt32(),
        Height = e.GetProperty("height").GetInt32(),
        Center = ReadPoint(e.GetProperty("center")),
        CoreSigma = e.GetProperty("coreSigma").GetDouble(),
        CoreBrightness = e.GetProperty("coreBrightness").GetDouble(),
        RingRadii = e.GetProperty("ringRadii").EnumerateArray().Select(r => r.GetDouble()).ToArray(),
        RingBrightness = e.GetProperty("ringBrightness").GetDouble(),
        RingWidth = e.GetProperty("ringWidth").GetDouble(),
        Asymmetry = e.GetProperty("asymmetry").GetDouble(),
        AsymmetryAngle = e.GetProperty("asymmetryAngle").GetDouble(),
        Background = e.GetProperty("background").GetDouble(),
        Noise = e.GetProperty("noise").GetDouble(),
        Seed = ReadUInt64(e.GetProperty("seed")),
    };

    /// <summary>Each recorded render: the C# frame matches the Swift PGM under the image parity rule.</summary>
    /// <param name="id">The case id.</param>
    [Theory]
    [MemberData(nameof(RenderIds))]
    public void Render_MatchesSwift(string id)
    {
        using var doc = Case(id);
        var root = doc.RootElement;
        var image = root.GetProperty("kind").GetString() == "defocused"
            ? StarRenderer.Render(ReadDefocused(root.GetProperty("defocused")))
            : StarRenderer.Render(ReadNearFocus(root.GetProperty("nearFocus")));
        ImageParity.AssertMatches(id, Pgm.Load(Path.Combine(Dir, root.GetProperty("file").GetString()!)), image, output);
    }

    /// <summary>The settings defaults equal Swift's.</summary>
    [Fact]
    public void Defaults_MatchSwift()
    {
        var d = new StarRenderer.Defocused();
        Assert.Equal((640, 480), (d.Width, d.Height));
        Assert.Equal(new Point2(319.5, 239.5), d.Center);
        Assert.Equal((120.0, 45.0), (d.OuterRadius, d.InnerRadius));
        Assert.Equal(Point2.Zero, d.ShadowOffset);
        Assert.Equal((12.0, 170.0, 1.5, 0.0, 3.0), (d.Background, d.Brightness, d.EdgeWidth, d.ThinSideBrightening, d.Noise));
        Assert.Equal(1UL, d.Seed);
        var n = new StarRenderer.NearFocus();
        Assert.Equal((320, 320), (n.Width, n.Height));
        Assert.Equal(new Point2(159.5, 159.5), n.Center);
        Assert.Equal((2.5, 220.0), (n.CoreSigma, n.CoreBrightness));
        Assert.Equal(new[] { 10.0, 15, 20 }, n.RingRadii);
        Assert.Equal((40.0, 1.5, 0.0, 0.0, 12.0, 2.0), (n.RingBrightness, n.RingWidth, n.Asymmetry, n.AsymmetryAngle, n.Background, n.Noise));
        Assert.Equal(1UL, n.Seed);
    }

    /// <summary>Settings compare by value (ring radii by content) and keep their own copy of the radii.</summary>
    [Fact]
    public void Settings_HaveValueSemantics()
    {
        Assert.Equal(new StarRenderer.Defocused(), new StarRenderer.Defocused());
        Assert.NotEqual(new StarRenderer.Defocused(), new StarRenderer.Defocused { Seed = 2 });
        var radii = new[] { 1.0, 2 };
        var a = new StarRenderer.NearFocus { RingRadii = radii };
        var b = new StarRenderer.NearFocus { RingRadii = new[] { 1.0, 2 } };
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        radii[0] = 5;
        Assert.Equal(new[] { 1.0, 2 }, a.RingRadii);
        Assert.NotEqual(a, new StarRenderer.NearFocus());
        Assert.Throws<ArgumentNullException>(() => new StarRenderer.NearFocus { RingRadii = null! });
    }

    /// <summary>Rendering is deterministic: the same settings give the same pixels; another seed changes the noise.</summary>
    [Fact]
    public void Render_IsDeterministic()
    {
        var s = new StarRenderer.Defocused { Width = 64, Height = 48, Center = new Point2(31.5, 23.5), OuterRadius = 15, InnerRadius = 5 };
        Assert.Equal(StarRenderer.Render(s).Pixels, StarRenderer.Render(s).Pixels);
        Assert.NotEqual(StarRenderer.Render(s).Pixels, StarRenderer.Render(s with { Seed = 2 }).Pixels);
    }

    /// <summary>
    /// Stars Swift cannot render (it traps converting a non-finite or huge bound to Int, or building a range whose
    /// lower bound is past its upper one for a star beyond the right or bottom edge) render as background and noise here.
    /// </summary>
    [Fact]
    public void Render_StarsSwiftTrapsOn_GiveBackground()
    {
        var blank = new StarRenderer.Defocused { Width = 40, Height = 30, Brightness = 0 };
        var expected = StarRenderer.Render(blank).Pixels;
        foreach (var center in new[]
                 {
                     new Point2(500, 15), new Point2(20, 400), new Point2(double.NaN, 15), new Point2(20, double.PositiveInfinity),
                     new Point2(-1e30, 15), new Point2(1e300, 1e300),
                 })
        {
            var s = blank with { Brightness = 170, Center = center };
            Assert.Equal(expected, StarRenderer.Render(s).Pixels);
        }
        Assert.Equal(expected, StarRenderer.Render(blank with { Brightness = 170, OuterRadius = double.NaN }).Pixels);
    }

    /// <summary>NaN and infinite levels clamp like Swift's <c>max(0, min(255, v.rounded()))</c>: NaN gives 255.</summary>
    [Fact]
    public void Render_NonFiniteLevels_ClampLikeSwift()
    {
        var s = new StarRenderer.Defocused { Width = 4, Height = 3, Brightness = 0, Noise = 0 };
        Assert.All(StarRenderer.Render(s with { Background = double.NaN }).Pixels, p => Assert.Equal(255, p));
        Assert.All(StarRenderer.Render(s with { Background = double.PositiveInfinity }).Pixels, p => Assert.Equal(255, p));
        Assert.All(StarRenderer.Render(s with { Background = double.NegativeInfinity }).Pixels, p => Assert.Equal(0, p));
        Assert.All(StarRenderer.Render(s with { Background = 12.5 }).Pixels, p => Assert.Equal(13, p));
        Assert.All(StarRenderer.Render(s with { Background = 254.5 }).Pixels, p => Assert.Equal(255, p));
        Assert.All(StarRenderer.Render(s with { Background = -0.5 }).Pixels, p => Assert.Equal(0, p));
        var n = new StarRenderer.NearFocus { Width = 4, Height = 3, CoreBrightness = 0, RingBrightness = 0, Noise = 0, Background = 0.5 };
        Assert.All(StarRenderer.Render(n).Pixels, p => Assert.Equal(1, p));
        // A zero core sigma gives 0/0 = NaN at the center pixel only (255); elsewhere exp(-inf) = 0.
        var sharp = StarRenderer.Render(n with { CoreBrightness = 10, CoreSigma = 0, Center = new Point2(1, 1) });
        Assert.Equal(255, sharp[1, 1]);
        Assert.Equal(1, sharp[0, 0]);
    }

    /// <summary>A size Swift's LumaImage rejects (not positive) throws ArgumentOutOfRangeException.</summary>
    [Fact]
    public void Render_BadSize_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StarRenderer.Render(new StarRenderer.Defocused { Width = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => StarRenderer.Render(new StarRenderer.NearFocus { Height = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => StarRenderer.Render(new StarRenderer.Defocused { Width = 100_000, Height = 100_000 }));
        Assert.Throws<ArgumentNullException>(() => StarRenderer.Render((StarRenderer.Defocused)null!));
        Assert.Throws<ArgumentNullException>(() => StarRenderer.Render((StarRenderer.NearFocus)null!));
    }

    /// <summary>Port of the Swift ring analyzer setup: the default star renders as a usable, collimated coarse frame.</summary>
    [Fact]
    public void DefaultStar_IsAnalysable()
    {
        var r = RingAnalyzer.Analyze(StarRenderer.Render(new StarRenderer.Defocused()));
        Assert.True(r.IsUsable);
        Assert.NotNull(r.Coarse);
        Assert.True(r.Coarse!.Offset.Length < 0.5);
    }
}
