using System.Runtime.InteropServices;
using SkiaSharp;
using Windows.Graphics.Imaging;

namespace ImageProcessor.Imaging;

/// <summary>
/// Decodes images through the Windows Imaging Component, for the formats SkiaSharp cannot
/// read: HEIC/HEIF (which needs the HEIF Image Extensions and HEVC Video Extensions from
/// the Microsoft Store; most Windows 11 machines have them) and TIFF. Used only as a
/// fallback, so everything SkiaSharp can read is decoded exactly as before.
/// </summary>
public static class WicDecoder
{
    /// <summary>The upright size of the image, or null if Windows has no codec that can open it.</summary>
    public static (int Width, int Height)? GetSize(string path)
    {
        try
        {
            return Task.Run(async () =>
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var stream = file.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                return ((int, int)?)((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
            }).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes an image upright, optionally downscaled so its longest side is at most
    /// <paramref name="maxDimension"/> pixels. Returns null if Windows cannot decode it.
    /// </summary>
    public static SKBitmap? Decode(string path, int maxDimension = 0, CancellationToken cancellationToken = default)
    {
        try
        {
            return Task.Run(() => DecodeAsync(path, maxDimension, cancellationToken), cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null; // no codec installed, or not an image Windows recognises
        }
    }

    private static async Task<SKBitmap?> DecodeAsync(string path, int maxDimension, CancellationToken cancellationToken)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var stream = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        cancellationToken.ThrowIfCancellationRequested();

        // The scaled size is given in the stored orientation; the pixels come back upright.
        uint width = decoder.PixelWidth, height = decoder.PixelHeight;
        if (width == 0 || height == 0)
        {
            return null;
        }
        var transform = new BitmapTransform();
        uint longest = Math.Max(width, height);
        if (maxDimension > 0 && longest > maxDimension)
        {
            double scale = (double)maxDimension / longest;
            width = Math.Max(1, (uint)Math.Round(width * scale));
            height = Math.Max(1, (uint)Math.Round(height * scale));
            transform.ScaledWidth = width;
            transform.ScaledHeight = height;
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] pixels = data.DetachPixelData();

        bool turned = decoder.OrientedPixelWidth != decoder.PixelWidth || decoder.OrientedPixelHeight != decoder.PixelHeight;
        int outWidth = (int)(turned ? height : width);
        int outHeight = (int)(turned ? width : height);
        if (pixels.Length != outWidth * outHeight * 4)
        {
            return null; // not the layout expected: safer to report it undecodable than to show garbage
        }

        var bitmap = new SKBitmap(new SKImageInfo(outWidth, outHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        return bitmap;
    }
}
