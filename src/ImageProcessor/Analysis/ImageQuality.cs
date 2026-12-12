using ImageProcessor.Imaging;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>
/// Measures of an image used to rank duplicates. Ranking order: more pixels,
/// then sharper, then larger file (less compression).
/// </summary>
public sealed record ImageQuality(int Width, int Height, double Sharpness, long FileSize) : IComparable<ImageQuality>
{
    /// <summary>Longest side to decode to when measuring sharpness.</summary>
    public const int DecodeSize = 512;

    public long PixelCount => (long)Width * Height;

    /// <summary>Returns the quality of a file, or null if it cannot be decoded.</summary>
    public static ImageQuality? Measure(string path, long fileSize, CancellationToken cancellationToken = default)
    {
        int width, height;
        using (var stream = File.OpenRead(path))
        using (var codec = SKCodec.Create(stream))
        {
            if (codec is null)
            {
                return null;
            }
            width = codec.Info.Width;
            height = codec.Info.Height;
        }

        using var bitmap = ImageDecoder.Decode(path, DecodeSize, cancellationToken);
        if (bitmap is null)
        {
            return null;
        }

        return new ImageQuality(width, height, LaplacianVariance(bitmap), fileSize);
    }

    /// <summary>
    /// Variance of the Laplacian over the grayscale image. Higher means more
    /// fine detail (sharper); blurred images score low.
    /// </summary>
    public static double LaplacianVariance(SKBitmap bitmap)
    {
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            using var converted = bitmap.Copy(SKColorType.Bgra8888)
                ?? throw new InvalidOperationException("Could not convert bitmap to BGRA.");
            return LaplacianVariance(converted);
        }

        int width = bitmap.Width;
        int height = bitmap.Height;
        if (width < 3 || height < 3)
        {
            return 0;
        }

        int rowBytes = bitmap.RowBytes;
        var pixels = bitmap.GetPixelSpan();
        var gray = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            int offset = y * rowBytes;
            int index = y * width;
            for (int x = 0; x < width; x++, offset += 4)
            {
                gray[index + x] = 0.114f * pixels[offset] + 0.587f * pixels[offset + 1] + 0.299f * pixels[offset + 2];
            }
        }

        double sum = 0;
        double sumSquares = 0;
        long count = 0;
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            for (int x = 1; x < width - 1; x++)
            {
                int i = row + x;
                double lap = gray[i - width] + gray[i + width] + gray[i - 1] + gray[i + 1] - 4 * gray[i];
                sum += lap;
                sumSquares += lap * lap;
                count++;
            }
        }

        double mean = sum / count;
        return sumSquares / count - mean * mean;
    }

    public int CompareTo(ImageQuality? other)
    {
        if (other is null) return 1;
        int c = PixelCount.CompareTo(other.PixelCount);
        if (c != 0) return c;
        c = Sharpness.CompareTo(other.Sharpness);
        if (c != 0) return c;
        return FileSize.CompareTo(other.FileSize);
    }
}
