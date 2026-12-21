// windows/CollimationBuddy.Core/ImageOrientation.cs
// Purpose:
//   How camera frames are rotated and mirrored before analysis and display, and the matching
//   transform of image vectors and calibrations (port of ImageOrientation.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>
/// Writes an int-backed enum as its integer raw value (Swift's <c>enum E: Int, Codable</c>) and reads only
/// integers that name a member.
/// </summary>
/// <typeparam name="T">The enum type; its underlying type must be int.</typeparam>
public sealed class IntRawValueEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    /// <summary>Reads an enum from its integer raw value.</summary>
    /// <param name="reader">The reader, positioned at a number token.</param>
    /// <param name="typeToConvert">The enum type.</param>
    /// <param name="options">Serializer options.</param>
    /// <returns>The enum value.</returns>
    /// <exception cref="JsonException">When the token is not an integer naming a member.</exception>
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out int raw))
            throw new JsonException($"Expected an integer raw value for {typeof(T).Name}.");
        var value = (T)Enum.ToObject(typeof(T), raw);
        if (!Enum.IsDefined(value)) throw new JsonException($"{raw} is not a raw value of {typeof(T).Name}.");
        return value;
    }

    /// <summary>Writes the enum as its integer raw value.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    /// <param name="options">Serializer options.</param>
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(Convert.ToInt32(value));
}

/// <summary>
/// How camera frames are turned before analysis and display, clockwise as seen on screen.
/// The sensor delivers landscape frames, so an upright iPhone needs 90 degrees. The value is the angle in degrees,
/// which is also the Swift raw value and the JSON form.
/// </summary>
[JsonConverter(typeof(IntRawValueEnumConverter<ImageRotation>))]
public enum ImageRotation
{
    /// <summary>No rotation.</summary>
    None = 0,

    /// <summary>90 degrees clockwise.</summary>
    Clockwise90 = 90,

    /// <summary>A half turn.</summary>
    UpsideDown = 180,

    /// <summary>90 degrees counterclockwise (270 clockwise).</summary>
    Counterclockwise90 = 270,
}

/// <summary>The members Swift's <c>ImageRotation</c> has beyond its cases.</summary>
public static class ImageRotationExtensions
{
    /// <summary>Default for an iPhone held upright on the eyepiece (Swift's <c>ImageRotation.default</c>).</summary>
    public const ImageRotation Default = ImageRotation.Clockwise90;

    /// <summary>The degrees followed by a degree sign, for example "90&#176;".</summary>
    /// <param name="rotation">The rotation.</param>
    /// <returns>The title.</returns>
    public static string Title(this ImageRotation rotation) => $"{(int)rotation}\u00B0";

    /// <summary>A further 90 degrees clockwise.</summary>
    /// <param name="rotation">The rotation.</param>
    /// <returns>The next rotation.</returns>
    public static ImageRotation Next(this ImageRotation rotation) => (ImageRotation)(((int)rotation + 90) % 360);

    /// <summary>The rotation that takes frames turned by <paramref name="from"/> to frames turned by <paramref name="rotation"/>.</summary>
    /// <param name="rotation">The target rotation.</param>
    /// <param name="from">The rotation the frames already have.</param>
    /// <returns>The rotation between them.</returns>
    public static ImageRotation Relative(this ImageRotation rotation, ImageRotation from) =>
        (ImageRotation)(((int)rotation - (int)from + 360) % 360);

    /// <summary>A vector in image coordinates (y down) after this rotation.</summary>
    /// <param name="rotation">The rotation.</param>
    /// <param name="v">The vector.</param>
    /// <returns>The rotated vector.</returns>
    public static Point2 Rotate(this ImageRotation rotation, Point2 v) => rotation.Transform().Apply(v);

    /// <summary>The vector transform of the rotation.</summary>
    /// <param name="rotation">The rotation.</param>
    /// <returns>The transform.</returns>
    /// <exception cref="ArgumentOutOfRangeException">When the value is not one of the four cases (only possible through a cast).</exception>
    public static VectorTransform Transform(this ImageRotation rotation) => rotation switch
    {
        ImageRotation.None => VectorTransform.Identity,
        ImageRotation.Clockwise90 => new VectorTransform(0, -1, 1, 0),
        ImageRotation.UpsideDown => new VectorTransform(-1, 0, 0, -1),
        ImageRotation.Counterclockwise90 => new VectorTransform(0, 1, -1, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(rotation)),
    };
}

/// <summary>A quarter-turn or mirror of image vectors: v' = (a*x + b*y, c*x + d*y), entries 0 or +-1.</summary>
/// <param name="A">Top-left entry.</param>
/// <param name="B">Top-right entry.</param>
/// <param name="C">Bottom-left entry.</param>
/// <param name="D">Bottom-right entry.</param>
public readonly record struct VectorTransform(int A, int B, int C, int D)
{
    /// <summary>Leaves vectors alone.</summary>
    public static VectorTransform Identity { get; } = new(1, 0, 0, 1);

    /// <summary>Mirrors left to right.</summary>
    public static VectorTransform FlipHorizontal { get; } = new(-1, 0, 0, 1);

    /// <summary>Mirrors top to bottom.</summary>
    public static VectorTransform FlipVertical { get; } = new(1, 0, 0, -1);

    /// <summary>Applies the transform to a vector.</summary>
    /// <param name="v">The vector.</param>
    /// <returns>The transformed vector.</returns>
    public Point2 Apply(Point2 v) => new(A * v.X + B * v.Y, C * v.X + D * v.Y);

    /// <summary>This transform applied after <paramref name="first"/>.</summary>
    /// <param name="first">The transform applied first.</param>
    /// <returns>The combined transform (the matrix product this * first).</returns>
    public VectorTransform After(VectorTransform first) =>
        new(A * first.A + B * first.C, A * first.B + B * first.D, C * first.A + D * first.C, C * first.B + D * first.D);

    /// <summary>Rotations and mirrors are orthogonal: the inverse is the transpose.</summary>
    public VectorTransform Inverse => new(A, C, B, D);

    /// <summary>
    /// Text for failure messages. Written by hand because the generated one prints <see cref="Inverse"/>,
    /// which prints its own inverse, and so on until the stack overflows.
    /// </summary>
    /// <returns>The four entries.</returns>
    public override string ToString() => $"VectorTransform {{ A = {A}, B = {B}, C = {C}, D = {D} }}";
}

/// <summary>
/// How frames are turned and mirrored before analysis and display: rotated clockwise first, then flipped.
/// JSON has the Swift shape (all three keys required; rotation as an integer).
/// </summary>
public sealed record ImageOrientation
{
    /// <summary>The rotation, applied first. Defaults to <see cref="ImageRotationExtensions.Default"/>.</summary>
    [JsonRequired]
    public ImageRotation Rotation { get; init; } = ImageRotationExtensions.Default;

    /// <summary>Mirror left to right.</summary>
    [JsonRequired]
    public bool FlipHorizontal { get; init; }

    /// <summary>Mirror top to bottom.</summary>
    [JsonRequired]
    public bool FlipVertical { get; init; }

    /// <summary>What image vectors undergo: raw frame to oriented frame.</summary>
    [JsonIgnore]
    public VectorTransform Transform
    {
        get
        {
            var t = Rotation.Transform();
            if (FlipHorizontal) t = VectorTransform.FlipHorizontal.After(t);
            if (FlipVertical) t = VectorTransform.FlipVertical.After(t);
            return t;
        }
    }

    /// <summary>Takes vectors measured in frames oriented as <paramref name="old"/> to frames oriented as this.</summary>
    /// <param name="old">The orientation the vectors were measured under.</param>
    /// <returns>The transform between them.</returns>
    public VectorTransform Change(ImageOrientation old) => Transform.After(old.Transform.Inverse);
}

/// <summary>Swift's extensions on <c>LumaImage</c>, <c>ScrewCalibration</c> and <c>MountCalibration</c>.</summary>
public static class ImageOrientationExtensions
{
    /// <summary>The image turned clockwise by <paramref name="rotation"/> (width and height swap for 90 and 270 degrees).</summary>
    /// <param name="image">The image; not changed.</param>
    /// <param name="rotation">The rotation.</param>
    /// <returns>A new image (a copy even for <see cref="ImageRotation.None"/>, as Swift's value semantics give).</returns>
    /// <exception cref="ArgumentOutOfRangeException">When the rotation is not one of the four cases (only possible through a cast).</exception>
    public static LumaImage Rotated(this LumaImage image, ImageRotation rotation)
    {
        int w = image.Width, h = image.Height;
        var src = image.Pixels;
        if (rotation == ImageRotation.None) return new LumaImage(w, h, (byte[])src.Clone());
        var dst = new byte[w * h];
        switch (rotation)
        {
            case ImageRotation.Clockwise90:
                // (x, y) -> (h-1-y, x); the output is h wide.
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++) dst[x * h + (h - 1 - y)] = src[y * w + x];
                return new LumaImage(h, w, dst);
            case ImageRotation.UpsideDown:
                for (int i = 0, n = w * h; i < n; i++) dst[n - 1 - i] = src[i];
                return new LumaImage(w, h, dst);
            case ImageRotation.Counterclockwise90:
                // (x, y) -> (y, w-1-x); the output is h wide.
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++) dst[(w - 1 - x) * h + y] = src[y * w + x];
                return new LumaImage(h, w, dst);
            default:
                throw new ArgumentOutOfRangeException(nameof(rotation));
        }
    }

    /// <summary>The image mirrored left to right and/or top to bottom.</summary>
    /// <param name="image">The image; not changed.</param>
    /// <param name="horizontal">Mirror left to right.</param>
    /// <param name="vertical">Mirror top to bottom.</param>
    /// <returns>A new image of the same size (a copy even when neither flip is set).</returns>
    public static LumaImage Flipped(this LumaImage image, bool horizontal, bool vertical)
    {
        int w = image.Width, h = image.Height;
        var src = image.Pixels;
        var dst = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            int srow = (vertical ? h - 1 - y : y) * w, drow = y * w;
            for (int x = 0; x < w; x++) dst[drow + x] = src[srow + (horizontal ? w - 1 - x : x)];
        }
        return new LumaImage(w, h, dst);
    }

    /// <summary>The frame as the user has oriented it: rotated, then flipped.</summary>
    /// <param name="image">The image; not changed.</param>
    /// <param name="o">The orientation.</param>
    /// <returns>A new image.</returns>
    public static LumaImage Oriented(this LumaImage image, ImageOrientation o) =>
        image.Rotated(o.Rotation).Flipped(o.FlipHorizontal, o.FlipVertical);

    /// <summary>The same calibration for frames turned or mirrored by a further <paramref name="t"/>.</summary>
    /// <param name="calibration">The calibration; not changed.</param>
    /// <param name="t">The transform.</param>
    /// <returns>A new calibration with every response transformed.</returns>
    public static ScrewCalibration Transformed(this ScrewCalibration calibration, VectorTransform t) =>
        calibration with { Responses = calibration.Responses.ToDictionary(kv => kv.Key, kv => t.Apply(kv.Value)) };

    /// <summary>The same calibration for frames turned further by <paramref name="rotation"/>.</summary>
    /// <param name="calibration">The calibration; not changed.</param>
    /// <param name="rotation">The rotation.</param>
    /// <returns>A new calibration.</returns>
    public static ScrewCalibration RotatedBy(this ScrewCalibration calibration, ImageRotation rotation) =>
        calibration.Transformed(rotation.Transform());

    /// <summary>The same calibration for frames turned or mirrored by a further <paramref name="t"/>.</summary>
    /// <param name="calibration">The calibration; not changed.</param>
    /// <param name="t">The transform.</param>
    /// <returns>A new calibration with every response transformed (its own dictionary).</returns>
    public static MountCalibration Transformed(this MountCalibration calibration, VectorTransform t) =>
        calibration with { Responses = calibration.Responses.ToDictionary(kv => kv.Key, kv => t.Apply(kv.Value)) };

    /// <summary>The same calibration for frames turned further by <paramref name="rotation"/>.</summary>
    /// <param name="calibration">The calibration; not changed.</param>
    /// <param name="rotation">The rotation.</param>
    /// <returns>A new calibration.</returns>
    public static MountCalibration RotatedBy(this MountCalibration calibration, ImageRotation rotation) =>
        calibration.Transformed(rotation.Transform());
}
