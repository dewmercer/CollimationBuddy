// windows/CollimationBuddy.App/Services/JpegEncoder.cs
// Purpose:
//   Makes the small pictures kept with the history.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices.WindowsRuntime;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace CollimationBuddy.App.Services;

/// <summary>Encodes pictures with Windows' own JPEG encoder.</summary>
internal sealed class JpegEncoder : IJpegEncoder
{
    /// <inheritdoc/>
    /// <remarks>
    /// Windows offers only an asynchronous encoder, while the history is written by one job at a time on a worker
    /// thread. That thread is the one place that waits; the encoder never needs the UI thread, so it cannot deadlock.
    /// </remarks>
    public byte[]? Encode(LumaImage image, double quality, int maxDimension) =>
        Task.Run(() => EncodeAsync(image, quality, maxDimension)).GetAwaiter().GetResult();

    /// <summary>Encodes a picture.</summary>
    /// <param name="image">The picture.</param>
    /// <param name="quality">0 to 1.</param>
    /// <param name="maxDimension">The longer side is reduced to this many pixels.</param>
    /// <returns>The file's bytes.</returns>
    private static async Task<byte[]> EncodeAsync(LumaImage image, double quality, int maxDimension)
    {
        // The encoder refuses grayscale pixels.
        var pixels = new byte[image.Pixels.Length * 4];
        for (int i = 0; i < image.Pixels.Length; i++)
        {
            byte v = image.Pixels[i];
            pixels[4 * i] = pixels[4 * i + 1] = pixels[4 * i + 2] = v;
            pixels[4 * i + 3] = 255;
        }
        using var stream = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue((float)quality, PropertyType.Single) };
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)image.Width, (uint)image.Height, 96, 96, pixels);
        double scale = Math.Min(1, (double)maxDimension / Math.Max(image.Width, image.Height));
        if (scale < 1)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(image.Width * scale));
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(image.Height * scale));
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
