using SkiaSharp;

namespace ImageProcessor.Imaging;

/// <summary>A picture reduced to brightness (0 to 255), for analysis that works on shapes and not colour.</summary>
public sealed class GrayImage
{
    public GrayImage(int width, int height)
        : this(width, height, new float[width * height])
    {
    }

    private GrayImage(int width, int height, float[] pixels)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Row by row, <see cref="Width"/> values to a row.</summary>
    public float[] Pixels { get; }

    public float this[int x, int y] => Pixels[y * Width + x];

    public static GrayImage FromBitmap(SKBitmap bitmap)
    {
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            using var converted = bitmap.Copy(SKColorType.Bgra8888)
                ?? throw new InvalidOperationException("Could not convert bitmap to BGRA.");
            return FromBitmap(converted);
        }

        var image = new GrayImage(bitmap.Width, bitmap.Height);
        var source = bitmap.GetPixelSpan();
        int rowBytes = bitmap.RowBytes;
        for (int y = 0; y < image.Height; y++)
        {
            var row = source.Slice(y * rowBytes, image.Width * 4);
            int target = y * image.Width;
            for (int x = 0; x < image.Width; x++)
            {
                image.Pixels[target + x] = 0.114f * row[x * 4] + 0.587f * row[x * 4 + 1] + 0.299f * row[x * 4 + 2];
            }
        }
        return image;
    }

    /// <summary>The whole image at another size, each new pixel the average of the area it covers.</summary>
    public GrayImage Resize(int width, int height) => Resample(0, 0, Width, Height, width, height);

    /// <summary>
    /// The rectangle at (<paramref name="left"/>, <paramref name="top"/>), which need not fall
    /// on whole pixels, as an image of the given size; each new pixel is the average of the
    /// area it covers. Parts of the rectangle outside the image repeat its edge.
    /// </summary>
    public GrayImage Resample(double left, double top, double width, double height, int outWidth, int outHeight)
    {
        var (columnStart, columnWeights) = Spans(left, width, outWidth, Width);
        var (rowStart, rowWeights) = Spans(top, height, outHeight, Height);

        // Columns first, for the source rows the result needs; then rows.
        var narrow = new float[Height * outWidth];
        for (int y = 0; y < Height; y++)
        {
            int source = y * Width, target = y * outWidth;
            for (int x = 0; x < outWidth; x++)
            {
                var weights = columnWeights[x];
                int start = columnStart[x];
                float sum = 0;
                for (int k = 0; k < weights.Length; k++)
                {
                    sum += weights[k] * Pixels[source + Math.Clamp(start + k, 0, Width - 1)];
                }
                narrow[target + x] = sum;
            }
        }

        var result = new GrayImage(outWidth, outHeight);
        for (int y = 0; y < outHeight; y++)
        {
            var weights = rowWeights[y];
            int start = rowStart[y];
            int target = y * outWidth;
            for (int k = 0; k < weights.Length; k++)
            {
                int source = Math.Clamp(start + k, 0, Height - 1) * outWidth;
                float weight = weights[k];
                for (int x = 0; x < outWidth; x++)
                {
                    result.Pixels[target + x] += weight * narrow[source + x];
                }
            }
        }
        return result;
    }

    /// <summary>For each output position, the first source pixel it covers and the share of each one it covers.</summary>
    private static (int[] Start, float[][] Weights) Spans(double origin, double length, int count, int sourceLength)
    {
        var starts = new int[count];
        var weights = new float[count][];
        double step = length / count;
        for (int i = 0; i < count; i++)
        {
            double from = origin + i * step, to = from + step;
            int first = (int)Math.Floor(from);
            int last = Math.Max(first, (int)Math.Ceiling(to) - 1);
            var w = new float[last - first + 1];
            for (int k = 0; k < w.Length; k++)
            {
                double overlap = Math.Min(to, first + k + 1) - Math.Max(from, first + k);
                w[k] = (float)(Math.Max(overlap, 0) / step);
            }
            starts[i] = first;
            weights[i] = w;
        }
        return (starts, weights);
    }

    /// <summary>Each pixel replaced by the average of the square of side 2 x <paramref name="radius"/> + 1 around it.</summary>
    public GrayImage BoxBlur(int radius)
    {
        var across = new float[Pixels.Length];
        float size = 2 * radius + 1;
        for (int y = 0; y < Height; y++)
        {
            int row = y * Width;
            for (int x = 0; x < Width; x++)
            {
                float sum = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    sum += Pixels[row + Math.Clamp(x + k, 0, Width - 1)];
                }
                across[row + x] = sum / size;
            }
        }

        var result = new GrayImage(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            int target = y * Width;
            for (int k = -radius; k <= radius; k++)
            {
                int source = Math.Clamp(y + k, 0, Height - 1) * Width;
                for (int x = 0; x < Width; x++)
                {
                    result.Pixels[target + x] += across[source + x] / size;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// How alike two images of the same size are, ignoring overall brightness and contrast:
    /// 1 for the same picture, around 0 for unrelated ones.
    /// </summary>
    public double Correlation(GrayImage other)
    {
        if (other.Width != Width || other.Height != Height)
        {
            throw new ArgumentException("Images must be the same size.", nameof(other));
        }

        double sumA = 0, sumB = 0;
        for (int i = 0; i < Pixels.Length; i++)
        {
            sumA += Pixels[i];
            sumB += other.Pixels[i];
        }
        double meanA = sumA / Pixels.Length, meanB = sumB / Pixels.Length;
        double cross = 0, squaresA = 0, squaresB = 0;
        for (int i = 0; i < Pixels.Length; i++)
        {
            double a = Pixels[i] - meanA, b = other.Pixels[i] - meanB;
            cross += a * b;
            squaresA += a * a;
            squaresB += b * b;
        }
        double scale = Math.Sqrt(squaresA * squaresB);
        return scale <= 1e-9 ? 0 : cross / scale;
    }
}
