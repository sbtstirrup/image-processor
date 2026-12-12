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

    public static ulong Compute(SKBitmap bitmap) => HashOf(ImageSignature.ToGrayGrid(bitmap, Rows, Columns));

    /// <summary>Computes the hash from a square luminance grid (as <see cref="ImageSignature"/> builds).</summary>
    public static ulong ComputeFromGrid(double[,] grid) => HashOf(Resample(grid, Rows, Columns));

    /// <summary>Number of differing bits between two hashes (0 = identical).</summary>
    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    private static ulong HashOf(double[,] gray)
    {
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

    /// <summary>Area-averages a grid down to rows x columns, weighting partially covered cells by their overlap.</summary>
    private static double[,] Resample(double[,] source, int rows, int columns)
    {
        int sourceRows = source.GetLength(0);
        int sourceColumns = source.GetLength(1);
        var result = new double[rows, columns];
        double rowScale = (double)sourceRows / rows;
        double columnScale = (double)sourceColumns / columns;

        for (int r = 0; r < rows; r++)
        {
            double y0 = r * rowScale, y1 = (r + 1) * rowScale;
            for (int c = 0; c < columns; c++)
            {
                double x0 = c * columnScale, x1 = (c + 1) * columnScale;
                double sum = 0, weight = 0;
                for (int sy = (int)y0; sy < Math.Min(sourceRows, Math.Ceiling(y1)); sy++)
                {
                    double wy = Math.Min(y1, sy + 1) - Math.Max(y0, sy);
                    if (wy <= 0) continue;
                    for (int sx = (int)x0; sx < Math.Min(sourceColumns, Math.Ceiling(x1)); sx++)
                    {
                        double wx = Math.Min(x1, sx + 1) - Math.Max(x0, sx);
                        if (wx <= 0) continue;
                        sum += source[sy, sx] * wx * wy;
                        weight += wx * wy;
                    }
                }
                result[r, c] = weight == 0 ? 0 : sum / weight;
            }
        }
        return result;
    }
}
