using System.Drawing.Imaging;
using SkiaSharp;

namespace ImageProcessor.Imaging;

/// <summary>
/// Decodes image files via SkiaSharp. Used for previews now and for
/// pixel-level analysis (hashing, blur detection) later.
/// </summary>
public static class ImageDecoder
{
    /// <summary>
    /// Decodes an image, optionally downscaled so its longest side is at most
    /// <paramref name="maxDimension"/> pixels, with EXIF orientation applied.
    /// Returns null if the file cannot be decoded.
    /// </summary>
    public static SKBitmap? Decode(string path, int maxDimension = 0, CancellationToken cancellationToken = default) =>
        Decode(path, maxDimension, out _, cancellationToken);

    /// <summary>
    /// As <see cref="Decode(string, int, CancellationToken)"/>. <paramref name="complete"/> says
    /// whether the whole image was there: a truncated file still gives a picture, of its top part.
    /// </summary>
    public static SKBitmap? Decode(string path, int maxDimension, out bool complete, CancellationToken cancellationToken = default)
    {
        complete = false;
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
        {
            stream.Dispose();

            // A camera raw file: for anything smaller than full size, the JPEG the camera
            // stored inside it is the same shot and far quicker than developing the raw data.
            // It does not prove the raw data is all there, so "complete" stays false.
            if (maxDimension > 0 && RawPreview.Read(path) is { } preview)
            {
                using var data = SKData.CreateCopy(preview.Jpeg);
                using var previewCodec = SKCodec.Create(data);
                if (previewCodec is not null && Math.Max(previewCodec.Info.Width, previewCodec.Info.Height) >= maxDimension)
                {
                    var origin = previewCodec.EncodedOrigin == SKEncodedOrigin.TopLeft ? preview.Origin : previewCodec.EncodedOrigin;
                    if (DecodeWith(previewCodec, maxDimension, origin, out _, cancellationToken) is { } fromPreview)
                    {
                        return fromPreview;
                    }
                }
            }

            // Not a format SkiaSharp reads (HEIC, TIFF, raw): Windows may have a codec for it.
            var viaWindows = WicDecoder.Decode(path, maxDimension, cancellationToken);
            complete = viaWindows is not null;
            return viaWindows;
        }

        return DecodeWith(codec, maxDimension, codec.EncodedOrigin, out complete, cancellationToken);
    }

    /// <summary>
    /// As <see cref="Decode(string, int, out bool, CancellationToken)"/>, for an image held in
    /// memory in a format SkiaSharp reads. <paramref name="mark"/>, if given, may draw on the
    /// picture while it is still the way up it is stored, before it is turned upright.
    /// </summary>
    public static SKBitmap? Decode(byte[] encoded, int maxDimension, out bool complete, CancellationToken cancellationToken = default, Action<SKBitmap>? mark = null)
    {
        complete = false;
        using var data = SKData.CreateCopy(encoded);
        using var codec = SKCodec.Create(data);
        return codec is null ? null : DecodeWith(codec, maxDimension, codec.EncodedOrigin, out complete, cancellationToken, mark);
    }

    private static SKBitmap? DecodeWith(SKCodec codec, int maxDimension, SKEncodedOrigin origin, out bool complete, CancellationToken cancellationToken, Action<SKBitmap>? mark = null)
    {
        complete = false;
        cancellationToken.ThrowIfCancellationRequested();

        var info = codec.Info;
        var targetInfo = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);

        int longest = Math.Max(info.Width, info.Height);
        bool needsScaling = maxDimension > 0 && longest > maxDimension;
        if (needsScaling)
        {
            // JPEG decoders can decode directly at 1/2, 1/4, 1/8 size, which is far
            // cheaper than decoding full size and resizing. Other formats return the
            // full size here and are resized below.
            var scaled = codec.GetScaledDimensions((float)maxDimension / longest);
            targetInfo = targetInfo.WithSize(scaled.Width, scaled.Height);
        }

        var bitmap = new SKBitmap(targetInfo);
        var result = codec.GetPixels(targetInfo, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            return null;
        }
        complete = result == SKCodecResult.Success && info.Width > 0 && info.Height > 0;

        if (cancellationToken.IsCancellationRequested)
        {
            bitmap.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (needsScaling && Math.Max(bitmap.Width, bitmap.Height) > maxDimension)
        {
            double scale = (double)maxDimension / Math.Max(bitmap.Width, bitmap.Height);
            var size = new SKSizeI(
                Math.Max(1, (int)Math.Round(bitmap.Width * scale)),
                Math.Max(1, (int)Math.Round(bitmap.Height * scale)));
            var resized = bitmap.Resize(size, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            bitmap.Dispose();
            if (resized is null)
            {
                return null;
            }
            bitmap = resized;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            bitmap.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        mark?.Invoke(bitmap);
        return ApplyOrientation(bitmap, origin);
    }

    /// <summary>
    /// The stored pixel size of an image and, when SkiaSharp reads it, its format. The format
    /// is null for one only Windows can decode. Null if nothing can open the file.
    /// </summary>
    public static (int Width, int Height, SKEncodedImageFormat? Format)? GetInfo(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var codec = SKCodec.Create(stream))
        {
            if (codec is not null)
            {
                return (codec.Info.Width, codec.Info.Height, codec.EncodedFormat);
            }
        }
        return WicDecoder.GetSize(path) is { } size ? (size.Width, size.Height, null) : null;
    }

    /// <summary>
    /// Decodes an image into a GDI+ <see cref="Bitmap"/> suitable for a PictureBox.
    /// </summary>
    public static Bitmap? DecodeToBitmap(string path, int maxDimension = 0, CancellationToken cancellationToken = default)
    {
        using var skBitmap = Decode(path, maxDimension, cancellationToken);
        return skBitmap is null ? null : ToBitmap(skBitmap);
    }

    /// <summary>
    /// Copies an <see cref="SKBitmap"/> into a new GDI+ bitmap.
    /// </summary>
    public static Bitmap ToBitmap(SKBitmap skBitmap)
    {
        var bitmap = new Bitmap(skBitmap.Width, skBitmap.Height, PixelFormat.Format32bppPArgb);
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var dstInfo = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var pixmap = skBitmap.PeekPixels();
            if (pixmap is null || !pixmap.ReadPixels(dstInfo, data.Scan0, data.Stride))
            {
                throw new InvalidOperationException("Failed to copy pixels into GDI+ bitmap.");
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return bitmap;
    }

    /// <summary>
    /// Returns a bitmap rotated/flipped so it displays upright according to the
    /// EXIF orientation the codec reported. Takes ownership of <paramref name="source"/>.
    /// </summary>
    private static SKBitmap ApplyOrientation(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft)
        {
            return source;
        }

        bool swapAxes = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int width = swapAxes ? source.Height : source.Width;
        int height = swapAxes ? source.Width : source.Height;

        var rotated = new SKBitmap(new SKImageInfo(width, height, source.ColorType, source.AlphaType));
        using (var canvas = new SKCanvas(rotated))
        {
            // Canvas transforms compose so the last call applies to the source first.
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:      // mirror horizontal
                    canvas.Scale(-1, 1, width / 2f, 0);
                    break;
                case SKEncodedOrigin.BottomRight:   // rotate 180
                    canvas.RotateDegrees(180, width / 2f, height / 2f);
                    break;
                case SKEncodedOrigin.BottomLeft:    // mirror vertical
                    canvas.Scale(1, -1, 0, height / 2f);
                    break;
                case SKEncodedOrigin.LeftTop:       // transpose
                    canvas.Scale(-1, 1, width / 2f, 0);
                    canvas.Translate(width, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightTop:      // rotate 90 CW
                    canvas.Translate(width, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightBottom:   // transverse
                    canvas.Scale(1, -1, 0, height / 2f);
                    canvas.Translate(width, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.LeftBottom:    // rotate 270 CW
                    canvas.Translate(0, height);
                    canvas.RotateDegrees(-90);
                    break;
            }
            // Pure rotations/flips need no filtering.
            canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        }

        source.Dispose();
        return rotated;
    }
}
