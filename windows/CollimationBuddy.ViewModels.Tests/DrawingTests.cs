// windows/CollimationBuddy.ViewModels.Tests/DrawingTests.cs
// Purpose:
//   Tests of what is drawn over the picture, and of the picture itself.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Drawing;
using CollimationBuddy.ViewModels.Panels;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of the drawing calculations.</summary>
public class DrawingTests
{
    /// <summary>A 100 × 50 picture in a 400 × 400 view: four times as large, centered.</summary>
    private static readonly PictureLayout Layout = PictureLayout.Fit(100, 50, 400, 400)!.Value;

    /// <summary>A coarse result with a shadow offset of (3, 0) in a ring of radius 20 around (50, 25).</summary>
    /// <param name="outer">The outer circle's radius.</param>
    /// <returns>The result.</returns>
    private static AnalysisResult Coarse(double outer = 20) => new(AnalysisMode.Coarse, AnalysisQuality.None, 100, 50, 5, 200, new Point2(50, 25), 20, 0,
        new CoarseMeasurement(new Circle(new Point2(50, 25), outer), new Circle(new Point2(53, 25), 6), new Point2(3, 0), 0.15, 0, 0.1, 0.1), null, null);

    /// <summary>A fine result with its core at (40, 20) and brighter rings below.</summary>
    /// <param name="asymmetry">How much brighter.</param>
    /// <returns>The result.</returns>
    private static AnalysisResult Fine(double asymmetry = 0.5) => new(AnalysisMode.Fine, AnalysisQuality.None, 100, 50, 5, 200, new Point2(41, 21), 9, 0, null,
        new FineMeasurement(new Point2(40, 20), 2, 4, 10, asymmetry, Math.PI / 2, new double[] { 1 }), 3);

    /// <summary>A smoothed measurement.</summary>
    /// <param name="mode">Its mode.</param>
    /// <param name="vector">Its direction and size.</param>
    /// <param name="error">Its error.</param>
    /// <returns>The estimate.</returns>
    private static RollingEstimator.Estimate Smoothed(AnalysisMode mode, Point2 vector, double error) => new(mode, vector, error, 20, 1, 15);

    /// <summary>The shapes for a result.</summary>
    /// <param name="result">The result.</param>
    /// <param name="estimate">The smoothed measurement.</param>
    /// <returns>The shapes.</returns>
    private static IReadOnlyList<OverlayShape> Shapes(AnalysisResult? result, RollingEstimator.Estimate? estimate = null) =>
        OverlayScene.Build(result, estimate, CollimationTolerance.Standard, Layout);

    /// <summary>The arrow's lines: the shaft first, then the two sides of the head.</summary>
    /// <param name="shapes">All shapes.</param>
    /// <returns>The arrow's lines.</returns>
    private static OverlayLine[] Arrow(IReadOnlyList<OverlayShape> shapes) => shapes.OfType<OverlayLine>().Where(l => l.Width == 2.5).ToArray();

    /// <summary>The picture is as large as fits and centered; pixel (0, 0) means the middle of the first pixel.</summary>
    [Fact]
    public void ThePictureFitsAndPixelCentersMap()
    {
        Assert.Equal((0.0, 100.0, 400.0, 200.0, 4.0), (Layout.X, Layout.Y, Layout.Width, Layout.Height, Layout.Scale));
        Assert.Equal(new Point2(2, 102), Layout.Map(new Point2(0, 0)));
        Assert.Equal(new Point2(398, 298), Layout.Map(new Point2(99, 49)));
        PictureLayout tall = PictureLayout.Fit(100, 50, 50, 400)!.Value;
        Assert.Equal((0.0, 187.5), (tall.X, tall.Y));
    }

    /// <summary>There is no layout without room or a picture.</summary>
    /// <param name="width">The picture's width.</param>
    /// <param name="viewWidth">The view's width.</param>
    [Theory]
    [InlineData(0, 400)]
    [InlineData(100, 0)]
    [InlineData(100, double.NaN)]
    [InlineData(100, double.PositiveInfinity)]
    public void NothingFitsNowhere(int width, double viewWidth) => Assert.Null(PictureLayout.Fit(width, 50, viewWidth, 400));

    /// <summary>The middle of the picture is always marked.</summary>
    [Fact]
    public void TheMiddleIsMarked()
    {
        OverlayLine[] lines = Shapes(null).Cast<OverlayLine>().ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Contains(lines, l => l.From == new Point2(188, 200) && l.To == new Point2(212, 200));
        Assert.Contains(lines, l => l.From == new Point2(200, 188) && l.To == new Point2(200, 212));
    }

    /// <summary>Coarse mode shows both circles, their middles, and an arrow 8 times the offset.</summary>
    [Fact]
    public void CoarseShowsBothCirclesAndTheOffset()
    {
        IReadOnlyList<OverlayShape> shapes = Shapes(Coarse());
        OverlayCircle[] circles = shapes.OfType<OverlayCircle>().ToArray();
        Assert.Equal(new[] { 80.0, 24.0 }, circles.Select(c => c.Radius));
        Assert.All(circles, c => Assert.False(c.Dashed));
        Assert.Equal(6, shapes.OfType<OverlayLine>().Count(l => l.Width < 2.5)); // the picture's middle and two crosses
        OverlayLine[] arrow = Arrow(shapes);
        Assert.Equal(3, arrow.Length);
        Assert.Equal(Layout.Map(new Point2(50, 25)), arrow[0].From);
        Assert.Equal(3 * 8 * 4.0, arrow[0].To.X - arrow[0].From.X, 6);
        Assert.All(arrow, l => Assert.Equal(OverlayScene.Yellow, l.Color));
        Assert.Equal(12, (arrow[1].To - arrow[1].From).Length, 6);
    }

    /// <summary>The smoothed offset is preferred, but only in its own mode; the arrow is green within tolerance.</summary>
    [Fact]
    public void TheArrowFollowsTheSmoothedReading()
    {
        OverlayLine shaft = Arrow(Shapes(Coarse(), Smoothed(AnalysisMode.Coarse, new Point2(0, 1), 0.001)))[0];
        Assert.Equal(32, shaft.To.Y - shaft.From.Y, 6);
        Assert.Equal(OverlayScene.Green, shaft.Color);
        shaft = Arrow(Shapes(Coarse(), Smoothed(AnalysisMode.Fine, new Point2(0, 1), 0.001)))[0];
        Assert.Equal(96, shaft.To.X - shaft.From.X, 6);
        Assert.Equal(OverlayScene.Yellow, shaft.Color);
    }

    /// <summary>An arrow of 3 pixels or less only covers the star.</summary>
    [Fact]
    public void ATinyArrowIsHidden()
    {
        Assert.Empty(Arrow(Shapes(Coarse(), Smoothed(AnalysisMode.Coarse, new Point2(3 / 32.0, 0), 0.001))));
        Assert.Equal(3, Arrow(Shapes(Coarse(), Smoothed(AnalysisMode.Coarse, new Point2(3.1 / 32, 0), 0.001))).Length);
    }

    /// <summary>Fine mode shows the core, the measured rings, and an arrow to the bright side.</summary>
    [Fact]
    public void FineShowsTheCoreAndTheBrightSide()
    {
        IReadOnlyList<OverlayShape> shapes = Shapes(Fine());
        Assert.Equal(new[] { (8.0, false), (16.0, true), (40.0, true) }, shapes.OfType<OverlayCircle>().Select(c => (c.Radius, c.Dashed)));
        OverlayLine shaft = Arrow(shapes)[0];
        Assert.Equal(Layout.Map(new Point2(40, 20)), shaft.From);
        Assert.Equal(0.5 * 10 * 2 * 4, shaft.To.Y - shaft.From.Y, 6);
        Assert.Equal(0, shaft.To.X - shaft.From.X, 6);
    }

    /// <summary>A value that is not a number draws nothing: WinUI would fail on it.</summary>
    [Fact]
    public void NotANumberDrawsNothing()
    {
        Assert.Empty(Arrow(Shapes(Coarse(), Smoothed(AnalysisMode.Coarse, new Point2(double.NaN, 0), 0.1))));
        Assert.Empty(Arrow(Shapes(Fine(double.PositiveInfinity))));
        Assert.DoesNotContain(Shapes(Coarse(double.NaN)).OfType<OverlayCircle>(), c => !double.IsFinite(c.Radius));
        Assert.Single(Shapes(Coarse(-1)).OfType<OverlayCircle>());
    }

    /// <summary>The zoomed star has the margins of the Apple apps and stays inside the picture.</summary>
    [Fact]
    public void TheStarIsCutOut()
    {
        Assert.Equal(new PixelRect(25, 0, 50, 50), StarCrop.Rect(Coarse())); // half of 25 around (50, 25)
        Assert.Equal(new PixelRect(28, 8, 24, 24), StarCrop.Rect(Fine())); // 3 × 3 and 1.1 × 10 are below the least half of 12
        AnalysisResult plain = Coarse() with { Coarse = null, StarRadius = 10, StarCenter = new Point2(95, 25) };
        Assert.Equal(new PixelRect(79, 9, 21, 32), StarCrop.Rect(plain)); // 1.6 × 10, cut off at the right
        Assert.Equal(new PixelRect(4, 0, 72, 50), StarCrop.Rect(Fine() with { HalfFluxRadius = 12 }));
    }

    /// <summary>Without a star, or with one outside the picture, nothing is cut out.</summary>
    [Fact]
    public void WithoutAStarNothingIsCutOut()
    {
        Assert.Null(StarCrop.Rect(Coarse() with { Coarse = null, StarCenter = null }));
        Assert.Null(StarCrop.Rect(Coarse() with { Coarse = null, StarCenter = new Point2(500, 25) }));
        Assert.Null(StarCrop.Rect(Coarse(double.NaN)));
        Assert.Null(StarCrop.Rect(Coarse() with { Coarse = null, StarCenter = new Point2(double.NaN, 25) }));
        Assert.Equal(new PixelRect(0, 0, 100, 50), StarCrop.Rect(Coarse(1e12)));
    }

    /// <summary>The trend has the smallest size at the top and the best as a level line.</summary>
    [Fact]
    public void TheTrendHasSmallAtTheTop()
    {
        Sparkline line = Sparkline.Build(new double[] { 4, 2, 3 }, 2, 100, 24)!;
        Assert.Equal(new[] { new Point2(0, 22), new Point2(50, 2), new Point2(100, 12) }, line.Points);
        Assert.Equal(2, line.BestY);
        Assert.Null(Sparkline.Build(new double[] { 4 }, 4, 100, 24));
        Assert.Null(Sparkline.Build(new[] { 4, double.NaN }, 4, 100, 24));
        Assert.All(Sparkline.Build(new double[] { 0, 0 }, 0, 100, 24)!.Points, p => Assert.True(double.IsFinite(p.Y)));
    }

    /// <summary>The arrow buttons stand just outside the picture, or inside the view when there is no room.</summary>
    [Fact]
    public void ArrowButtonsStandAroundThePicture()
    {
        JogLayout wide = JogLayout.Around(Layout, 400, 400, 0, 44);
        Assert.Equal((new Point2(200, 72), new Point2(200, 328)), (wide.Up, wide.Down)); // 28 outside
        Assert.Equal((new Point2(28, 200), new Point2(372, 200)), (wide.Left, wide.Right)); // no room beside it
        JogLayout full = JogLayout.Around(PictureLayout.Fit(400, 400, 400, 400)!.Value, 400, 400, 60, 44);
        Assert.Equal((new Point2(200, 88), new Point2(200, 372)), (full.Up, full.Down)); // below the panel, above the edge
        JogLayout flat = JogLayout.Around(PictureLayout.Fit(100, 50, 400, 90)!.Value, 400, 90, 0, 44);
        Assert.True(flat.Down.Y - flat.Up.Y >= 88, "the buttons must not cover each other");
    }

    /// <summary>The history chart starts at zero, ends at a round number, and spaces the sessions by date.</summary>
    [Fact]
    public void TheHistoryIsSpacedByDate()
    {
        var day = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        HistoryChart chart = HistoryChart.Build(new HistoryPoint[] { new(day, 9), new(day.AddDays(1), 3), new(day.AddDays(4), 0) }, 100, 50)!;
        Assert.Equal(10, chart.Maximum);
        Assert.Equal(new[] { new Point2(0, 5), new Point2(25, 35), new Point2(100, 50) }, chart.Points);
        Assert.Equal(new Point2(50, 50), HistoryChart.Build(new HistoryPoint[] { new(day, 0), new(day, 0) }, 100, 50)!.Points[0]); // one moment: the middle
        Assert.Null(HistoryChart.Build(new HistoryPoint[] { new(day, 1) }, 100, 50));
    }

    /// <summary>The top of the chart is the next of 1, 2 or 5 times a power of ten.</summary>
    /// <param name="value">The highest value.</param>
    /// <param name="top">The top.</param>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(0.4, 1)]
    [InlineData(1.2, 2)]
    [InlineData(5, 5)]
    [InlineData(5.1, 10)]
    [InlineData(34, 50)]
    public void TheTopIsRound(double value, double top) => Assert.Equal(top, HistoryChart.Top(value));

    /// <summary>The picture is gray by day and red at night.</summary>
    [Fact]
    public void ThePictureIsRedAtNight()
    {
        var image = new LumaImage(2, 1, new byte[] { 200, 0 });
        var pixels = new byte[8];
        PicturePixels.Fill(image, night: false, pixels);
        Assert.Equal(new byte[] { 200, 200, 200, 255, 0, 0, 0, 255 }, pixels);
        PicturePixels.Fill(image, night: true, pixels);
        Assert.Equal(new byte[] { 24, 24, 200, 255, 0, 0, 0, 255 }, pixels);
        Assert.Throws<ArgumentException>(() => PicturePixels.Fill(image, night: false, new byte[7]));
    }
}
