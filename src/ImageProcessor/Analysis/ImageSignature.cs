using System.Numerics;
using ImageProcessor.Imaging;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>How a copy has been turned or flipped relative to the original.</summary>
public enum ImageTransform
{
    None,
    Rotated90,
    Rotated180,
    Rotated270,
    Mirrored,
    MirroredRotated90,
    FlippedVertically,
    MirroredRotated270,
}

/// <summary>Result of comparing two signatures: the bit distances under the best-fitting transform.</summary>
public readonly record struct SignatureMatch(int DifferenceDistance, int FrequencyDistance, ImageTransform Transform)
{
    /// <summary>Larger of the two distances: both hashes must agree for a match.</summary>
    public int Distance => Math.Max(DifferenceDistance, FrequencyDistance);

    public bool IsWithin(int threshold) => DifferenceDistance <= threshold && FrequencyDistance <= threshold;

    public string DescribeTransform() => Transform switch
    {
        ImageTransform.None => "",
        ImageTransform.Rotated90 => "rotated 90°",
        ImageTransform.Rotated180 => "rotated 180°",
        ImageTransform.Rotated270 => "rotated 270°",
        ImageTransform.Mirrored => "mirrored",
        ImageTransform.FlippedVertically => "flipped vertically",
        _ => "mirrored and rotated",
    };
}

/// <summary>
/// Two 64-bit perceptual hashes of an image, each computed for all eight ways
/// of turning or flipping it, so copies that were rotated or mirrored still match.
/// <list type="bullet">
/// <item>dHash: sign of the luminance gradient across a 9x8 grid. Robust to resizing and recompression.</item>
/// <item>pHash: sign of the lowest 8x8 DCT coefficients of a 32x32 grey version relative to their median.
/// Captures the overall structure, so two flat images that happen to share a gradient pattern are told apart.</item>
/// </list>
/// A pair counts as the same picture only when both hashes agree under the same transform.
/// </summary>
public sealed class ImageSignature
{
    private const int GridSize = 32;
    private const int TransformCount = 8;

    private readonly ulong[] _difference;
    private readonly ulong[] _frequency;

    private ImageSignature(ulong[] difference, ulong[] frequency)
    {
        _difference = difference;
        _frequency = frequency;
    }

    /// <summary>The hashes in a form that can be stored and read back: see <see cref="AnalysisCache"/>.</summary>
    public sealed record Data(ulong[] Difference, ulong[] Frequency);

    public Data ToData() => new(_difference, _frequency);

    /// <summary>Null when <paramref name="data"/> is absent or not the shape this version writes.</summary>
    public static ImageSignature? FromData(Data? data) =>
        data is { Difference.Length: TransformCount, Frequency.Length: TransformCount } ? new ImageSignature(data.Difference, data.Frequency) : null;

    /// <summary>The untransformed dHash.</summary>
    public ulong DifferenceHash => _difference[0];

    /// <summary>The untransformed pHash.</summary>
    public ulong FrequencyHash => _frequency[0];

    /// <summary>Longest side to decode to before hashing.</summary>
    public const int DecodeSize = 64;

    /// <summary>The signature of <paramref name="file"/>, from the cache when the file is unchanged since it was last computed.</summary>
    public static ImageSignature? Compute(Scanning.ImageFile file, CancellationToken cancellationToken = default) =>
        FromData(AnalysisCache.Shared.GetOrCompute(file, AnalysisCache.Signature, () =>
        {
            using var bitmap = ImageDecoder.Decode(file.Path, DecodeSize, out bool complete, cancellationToken);
            if (complete)
            {
                ReadabilityChecker.NoteDecoded(file);
            }
            return bitmap is null ? null : Compute(bitmap).ToData();
        }));

    public static ImageSignature? Compute(string path, CancellationToken cancellationToken = default)
    {
        using var bitmap = ImageDecoder.Decode(path, DecodeSize, cancellationToken);
        return bitmap is null ? null : Compute(bitmap);
    }

    public static ImageSignature Compute(SKBitmap bitmap)
    {
        var grid = ToGrayGrid(bitmap, GridSize, GridSize);
        var difference = new ulong[TransformCount];
        var frequency = new ulong[TransformCount];
        for (int t = 0; t < TransformCount; t++)
        {
            var transformed = Transform(grid, (ImageTransform)t);
            difference[t] = PerceptualHash.ComputeFromGrid(transformed);
            frequency[t] = FrequencyHashOf(transformed);
        }
        return new ImageSignature(difference, frequency);
    }

    /// <summary>
    /// Compares this signature with another under every transform and returns the
    /// closest fit. Transform tells how <paramref name="other"/> is turned relative to this.
    /// </summary>
    public SignatureMatch CompareTo(ImageSignature other)
    {
        var best = new SignatureMatch(int.MaxValue, int.MaxValue, ImageTransform.None);
        for (int t = 0; t < TransformCount; t++)
        {
            int d = BitOperations.PopCount(_difference[0] ^ other._difference[t]);
            int f = BitOperations.PopCount(_frequency[0] ^ other._frequency[t]);
            int worst = Math.Max(d, f);
            if (worst < best.Distance || (worst == best.Distance && d + f < best.DifferenceDistance + best.FrequencyDistance))
            {
                best = new SignatureMatch(d, f, Inverse((ImageTransform)t));
            }
        }
        return best;
    }

    /// <summary>
    /// The comparison finds which transform of the other image lines up with this one;
    /// the copy is turned the opposite way. Only the quarter turns differ from their inverse.
    /// </summary>
    private static ImageTransform Inverse(ImageTransform transform) => transform switch
    {
        ImageTransform.Rotated90 => ImageTransform.Rotated270,
        ImageTransform.Rotated270 => ImageTransform.Rotated90,
        _ => transform,
    };

    /// <summary>Distance with no rotation or mirroring allowed.</summary>
    public SignatureMatch CompareUpright(ImageSignature other) => new(
        BitOperations.PopCount(_difference[0] ^ other._difference[0]),
        BitOperations.PopCount(_frequency[0] ^ other._frequency[0]),
        ImageTransform.None);

    /// <summary>pHash: 2D DCT of the grid, keep the 8x8 lowest frequencies, threshold at their median.</summary>
    private static ulong FrequencyHashOf(double[,] grid)
    {
        const int keep = 8;
        int n = grid.GetLength(0);
        var cosines = CosineTable(n);

        // Separable DCT-II: rows first, then columns, only for the coefficients we keep.
        var rows = new double[n, keep];
        for (int y = 0; y < n; y++)
        {
            for (int u = 0; u < keep; u++)
            {
                double sum = 0;
                for (int x = 0; x < n; x++) sum += grid[y, x] * cosines[u, x];
                rows[y, u] = sum;
            }
        }

        var coefficients = new double[keep * keep];
        for (int v = 0; v < keep; v++)
        {
            for (int u = 0; u < keep; u++)
            {
                double sum = 0;
                for (int y = 0; y < n; y++) sum += rows[y, u] * cosines[v, y];
                coefficients[v * keep + u] = sum;
            }
        }

        // The DC term only encodes overall brightness, so it is left out of the median.
        var sorted = coefficients.Skip(1).OrderBy(c => c).ToArray();
        double median = (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;

        ulong hash = 0;
        for (int i = 0; i < coefficients.Length; i++)
        {
            hash <<= 1;
            if (coefficients[i] > median) hash |= 1;
        }
        return hash;
    }

    private static double[,]? _cosines;

    private static double[,] CosineTable(int n)
    {
        var table = _cosines;
        if (table is not null && table.GetLength(1) == n) return table;
        table = new double[n, n];
        for (int u = 0; u < n; u++)
        {
            for (int x = 0; x < n; x++)
            {
                table[u, x] = Math.Cos((2 * x + 1) * u * Math.PI / (2 * n));
            }
        }
        _cosines = table;
        return table;
    }

    /// <summary>Returns the grid turned or flipped as <paramref name="transform"/> describes.</summary>
    private static double[,] Transform(double[,] grid, ImageTransform transform)
    {
        int n = grid.GetLength(0);
        if (transform == ImageTransform.None) return grid;
        var result = new double[n, n];
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                var (sr, sc) = transform switch
                {
                    ImageTransform.Rotated90 => (n - 1 - c, r),
                    ImageTransform.Rotated180 => (n - 1 - r, n - 1 - c),
                    ImageTransform.Rotated270 => (c, n - 1 - r),
                    ImageTransform.Mirrored => (r, n - 1 - c),
                    ImageTransform.MirroredRotated90 => (c, r),
                    ImageTransform.FlippedVertically => (n - 1 - r, c),
                    ImageTransform.MirroredRotated270 => (n - 1 - c, n - 1 - r),
                    _ => (r, c),
                };
                result[r, c] = grid[sr, sc];
            }
        }
        return result;
    }

    /// <summary>Averages the bitmap into a rows x columns grid of luminance values, ignoring aspect ratio.</summary>
    internal static double[,] ToGrayGrid(SKBitmap bitmap, int rows, int columns)
    {
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            using var converted = bitmap.Copy(SKColorType.Bgra8888)
                ?? throw new InvalidOperationException("Could not convert bitmap to BGRA.");
            return ToGrayGrid(converted, rows, columns);
        }

        int width = bitmap.Width;
        int height = bitmap.Height;
        int rowBytes = bitmap.RowBytes;
        var pixels = bitmap.GetPixelSpan();
        var grid = new double[rows, columns];

        for (int r = 0; r < rows; r++)
        {
            int y0 = Math.Min(r * height / rows, height - 1);
            int y1 = Math.Min(Math.Max(y0 + 1, (r + 1) * height / rows), height);

            for (int c = 0; c < columns; c++)
            {
                int x0 = Math.Min(c * width / columns, width - 1);
                int x1 = Math.Min(Math.Max(x0 + 1, (c + 1) * width / columns), width);

                double sum = 0;
                int count = 0;
                for (int y = y0; y < y1; y++)
                {
                    int offset = y * rowBytes + x0 * 4;
                    for (int x = x0; x < x1; x++, offset += 4)
                    {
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
