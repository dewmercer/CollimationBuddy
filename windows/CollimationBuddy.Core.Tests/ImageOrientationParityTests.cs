// windows/CollimationBuddy.Core.Tests/ImageOrientationParityTests.cs
// Purpose:
//   Replays the cases in Parity/orientation (every orientation applied to a 5x3 image and a vector,
//   the rotation helpers, every orientation change and transformed calibrations) through the C# port
//   and compares with the Swift output: pixels and integers exactly, doubles within tolerance.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Parity tests for ImageOrientation.cs against the Swift fixtures.</summary>
public class ImageOrientationParityTests
{
    /// <summary>Absolute part of the double tolerance.</summary>
    private const double AbsTolerance = 1e-6;

    /// <summary>Relative part of the double tolerance.</summary>
    private const double RelTolerance = 1e-9;

    /// <summary>Fewest cases the index may list (16 orientations plus three more files).</summary>
    private const int MinimumCases = 19;

    /// <summary>Fixture folder, copied next to the test assembly by the csproj.</summary>
    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "Parity", "orientation");

    /// <summary>An image as the exporter wrote it.</summary>
    /// <param name="Width">Width in pixels.</param>
    /// <param name="Height">Height in pixels.</param>
    /// <param name="Pixels">Row-major pixels.</param>
    private sealed record Img(int Width, int Height, int[] Pixels)
    {
        /// <summary>The pixels as bytes (JSON arrays read as int[]; byte[] would expect base64).</summary>
        /// <returns>The pixel bytes.</returns>
        public byte[] Bytes() => Pixels.Select(p => checked((byte)p)).ToArray();
    }

    /// <summary>A vector transform as the exporter wrote it.</summary>
    /// <param name="A">Entry a.</param>
    /// <param name="B">Entry b.</param>
    /// <param name="C">Entry c.</param>
    /// <param name="D">Entry d.</param>
    private sealed record Tr(int A, int B, int C, int D)
    {
        /// <summary>The C# transform.</summary>
        /// <returns>The same entries as a <see cref="VectorTransform"/>.</returns>
        public VectorTransform ToTransform() => new(A, B, C, D);
    }

    /// <summary>One orientation case.</summary>
    /// <param name="Orientation">The orientation.</param>
    /// <param name="Image">The input image.</param>
    /// <param name="Oriented">Swift's oriented image.</param>
    /// <param name="Transform">Swift's transform.</param>
    /// <param name="Vector">The input vector.</param>
    /// <param name="OrientedVector">Swift's transformed vector.</param>
    private sealed record OrientCase(ImageOrientation Orientation, Img Image, Img Oriented, Tr Transform, Point2 Vector, Point2 OrientedVector);

    /// <summary>One rotation row.</summary>
    /// <param name="Rotation">The rotation.</param>
    /// <param name="Title">Swift's title.</param>
    /// <param name="Next">Swift's next.</param>
    /// <param name="Transform">Swift's transform.</param>
    /// <param name="Rotated">Swift's rotated vector.</param>
    /// <param name="Relative">Swift's relative(to:) for each rotation in case order.</param>
    private sealed record RotationRow(ImageRotation Rotation, string Title, ImageRotation Next, Tr Transform, Point2 Rotated, List<ImageRotation> Relative);

    /// <summary>The rotation case.</summary>
    /// <param name="DefaultRotation">Swift's default rotation.</param>
    /// <param name="Vector">The input vector.</param>
    /// <param name="Rows">One row per rotation.</param>
    private sealed record RotationsCase(ImageRotation DefaultRotation, Point2 Vector, List<RotationRow> Rows);

    /// <summary>One orientation pair.</summary>
    /// <param name="From">The old orientation.</param>
    /// <param name="To">The new orientation.</param>
    /// <param name="Change">Swift's change(from:).</param>
    /// <param name="After">Swift's to.transform.after(from.transform).</param>
    /// <param name="Inverse">Swift's from.transform.inverse.</param>
    private sealed record ChangeRow(ImageOrientation From, ImageOrientation To, Tr Change, Tr After, Tr Inverse);

    /// <summary>The changes case.</summary>
    /// <param name="Rows">One row per ordered pair.</param>
    private sealed record ChangesCase(List<ChangeRow> Rows);

    /// <summary>One transformed pair of calibrations.</summary>
    /// <param name="Transform">The transform applied.</param>
    /// <param name="Screw">Swift's transformed screw calibration.</param>
    /// <param name="Mount">Swift's transformed mount calibration.</param>
    private sealed record CalibrationRow(Tr Transform, ScrewCalibration Screw, MountCalibration Mount);

    /// <summary>The calibrations case.</summary>
    /// <param name="Screw">The source screw calibration.</param>
    /// <param name="Mount">The source mount calibration.</param>
    /// <param name="Rows">One row per transform.</param>
    private sealed record CalibrationsCase(ScrewCalibration Screw, MountCalibration Mount, List<CalibrationRow> Rows);

    /// <summary>Reads the case ids from index.json.</summary>
    /// <returns>The ids in file order.</returns>
    /// <exception cref="InvalidDataException">When the index is empty or malformed.</exception>
    private static List<string> LoadIndex() =>
        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(Dir, "index.json")), SwiftJson.Options)
        ?? throw new InvalidDataException("orientation/index.json is empty.");

    /// <summary>The case ids as xUnit theory data.</summary>
    public static IEnumerable<object[]> CaseIds => LoadIndex().Select(id => new object[] { id });

    /// <summary>Deserialises a case file.</summary>
    /// <typeparam name="T">The case type.</typeparam>
    /// <param name="id">The case id.</param>
    /// <returns>The case.</returns>
    /// <exception cref="InvalidDataException">When the file holds no case.</exception>
    private static T Load<T>(string id) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Dir, id + ".json")), SwiftJson.Options)
        ?? throw new InvalidDataException($"orientation/{id}.json is empty.");

    /// <summary>Asserts two doubles agree within the parity tolerance.</summary>
    /// <param name="expected">The Swift value.</param>
    /// <param name="actual">The C# value.</param>
    /// <param name="what">Description for the failure message.</param>
    private static void Near(double expected, double actual, string what) =>
        Assert.True(Math.Abs(actual - expected) <= AbsTolerance + RelTolerance * Math.Abs(expected), $"{what}: expected {expected:R}, got {actual:R}");

    /// <summary>Asserts two points agree within the parity tolerance.</summary>
    /// <param name="expected">The Swift point.</param>
    /// <param name="actual">The C# point.</param>
    /// <param name="what">Description for the failure message.</param>
    private static void Near(Point2 expected, Point2 actual, string what)
    {
        Near(expected.X, actual.X, what + ".x");
        Near(expected.Y, actual.Y, what + ".y");
    }

    /// <summary>Asserts a response dictionary matches.</summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <param name="expected">The Swift responses.</param>
    /// <param name="actual">The C# responses.</param>
    /// <param name="what">Description for the failure message.</param>
    private static void Near<TKey>(IReadOnlyDictionary<TKey, Point2> expected, IReadOnlyDictionary<TKey, Point2> actual, string what) where TKey : notnull
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (k, v) in expected) Near(v, actual[k], $"{what}[{k}]");
    }

    /// <summary>The index must list the cases, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void IndexListsTheCases() =>
        Assert.True(LoadIndex().Count >= MinimumCases, $"orientation/index.json lists fewer than {MinimumCases} cases.");

    /// <summary>Replays one case and compares every output.</summary>
    /// <param name="id">The case id.</param>
    /// <exception cref="InvalidDataException">When the case file is empty or of an unknown kind.</exception>
    [Theory]
    [MemberData(nameof(CaseIds))]
    public void MatchesSwift(string id)
    {
        if (id.StartsWith("orient-", StringComparison.Ordinal))
        {
            var c = Load<OrientCase>(id);
            var img = new LumaImage(c.Image.Width, c.Image.Height, c.Image.Bytes());
            var o = img.Oriented(c.Orientation);
            Assert.Equal((c.Oriented.Width, c.Oriented.Height), (o.Width, o.Height));
            Assert.Equal(c.Oriented.Bytes(), o.Pixels);
            Assert.Equal(c.Transform.ToTransform(), c.Orientation.Transform);
            Near(c.OrientedVector, c.Orientation.Transform.Apply(c.Vector), "orientedVector");
        }
        else if (id == "rotations")
        {
            var c = Load<RotationsCase>(id);
            Assert.Equal(ImageRotationExtensions.Default, c.DefaultRotation);
            var all = c.Rows.Select(r => r.Rotation).ToList();
            foreach (var r in c.Rows)
            {
                Assert.Equal(r.Title, r.Rotation.Title());
                Assert.Equal(r.Next, r.Rotation.Next());
                Assert.Equal(r.Transform.ToTransform(), r.Rotation.Transform());
                Near(r.Rotated, r.Rotation.Rotate(c.Vector), "rotated");
                for (int i = 0; i < all.Count; i++) Assert.Equal(r.Relative[i], r.Rotation.Relative(all[i]));
            }
        }
        else if (id == "changes")
        {
            var c = Load<ChangesCase>(id);
            Assert.Equal(256, c.Rows.Count);
            foreach (var r in c.Rows)
            {
                Assert.Equal(r.Change.ToTransform(), r.To.Change(r.From));
                Assert.Equal(r.After.ToTransform(), r.To.Transform.After(r.From.Transform));
                Assert.Equal(r.Inverse.ToTransform(), r.From.Transform.Inverse);
            }
        }
        else if (id == "calibrations")
        {
            var c = Load<CalibrationsCase>(id);
            Assert.NotEmpty(c.Rows);
            foreach (var r in c.Rows)
            {
                var t = r.Transform.ToTransform();
                var s = c.Screw.Transformed(t);
                Assert.Equal(r.Screw.Mode, s.Mode);
                Assert.Equal(r.Screw.Date, s.Date);
                Near(r.Screw.Responses, s.Responses, "screw");
                var m = c.Mount.Transformed(t);
                Assert.Equal((r.Mount.Rate, r.Mount.Lens, r.Mount.Date), (m.Rate, m.Lens, m.Date));
                Near(r.Mount.Zoom, m.Zoom, "zoom");
                Near(r.Mount.Responses, m.Responses, "mount");
            }
        }
        else throw new InvalidDataException($"orientation/{id}.json is an unknown case.");
    }
}
