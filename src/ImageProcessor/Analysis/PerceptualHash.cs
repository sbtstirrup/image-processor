using System.Numerics;
using ImageProcessor.Imaging;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>
/// 64-bit difference hash (dHash). Two images whose hashes differ in only a few
/// bits are visually near-identical: re-saved, resized or lightly recompressed
/// copies typically differ by 0 to 5 bits; unrelated photos by around 32.
/// </summary>
public static class PerceptualHash
{
    private const int Columns = 9;
    private const int Rows = 8;

    /// <summary>Longest side to decode to before hashing. Small keeps it fast; the hash only needs 9x8.</summary>
    public const int DecodeSize = 64;

    /// <summary>Computes the hash for a file, or null if it cannot be decoded.</summary>
    public static ulong? Compute(string path, CancellationToken cancellationToken = default)
    {
        using var bitmap = ImageDecoder.Decode(path, DecodeSize, cancellationToken);
        return bitmap is null ? null : Compute(bitmap);
    }

    public static ulong Compute(SKBitmap bitmap)
    {
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            using var converted = bitmap.Copy(SKColorType.Bgra8888)
                ?? throw new InvalidOperationException("Could not convert bitmap to BGRA.");
            return Compute(converted);
        }

        var gray = ToGrayGrid(bitmap);

        ulong hash = 0;
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Columns - 1; c++)
            {
                hash <<= 1;
                if (gray[r, c] < gray[r, c + 1])
                {
                    hash |= 1;
                }
            }
        }
        return hash;
    }

    /// <summary>Number of differing bits between two hashes (0 = identical).</summary>
    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>
    /// Averages the image into a 9x8 grid of luminance values. Area averaging
    /// (rather than point sampling) makes the hash stable across resizes.
    /// </summary>
    private static double[,] ToGrayGrid(SKBitmap bitmap)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        int rowBytes = bitmap.RowBytes;
        var pixels = bitmap.GetPixelSpan();
        var grid = new double[Rows, Columns];

        for (int r = 0; r < Rows; r++)
        {
            int y0 = r * height / Rows;
            int y1 = Math.Max(y0 + 1, (r + 1) * height / Rows);
            y1 = Math.Min(y1, height);
            if (y0 >= height) y0 = height - 1;

            for (int c = 0; c < Columns; c++)
            {
                int x0 = c * width / Columns;
                int x1 = Math.Max(x0 + 1, (c + 1) * width / Columns);
                x1 = Math.Min(x1, width);
                if (x0 >= width) x0 = width - 1;

                double sum = 0;
                int count = 0;
                for (int y = y0; y < y1; y++)
                {
                    int offset = y * rowBytes + x0 * 4;
                    for (int x = x0; x < x1; x++, offset += 4)
                    {
                        // BGRA byte order.
                        sum += 0.114 * pixels[offset] + 0.587 * pixels[offset + 1] + 0.299 * pixels[offset + 2];
                        count++;
                    }
                }
                grid[r, c] = count == 0 ? 0 : sum / count;
            }
        }
        return grid;
    }
}
