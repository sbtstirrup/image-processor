using System.Numerics;
using ImageProcessor.Imaging;

namespace ImageProcessor.Analysis;

/// <summary>
/// One recognisable spot in a picture: where it is (in pixels of the work picture), how
/// coarse a view of the picture it was found in, and a 128-bit fingerprint, in two halves,
/// of what surrounds it.
/// </summary>
public readonly record struct CropFeature(float X, float Y, byte Level, ulong Low, ulong High);

/// <summary>
/// Finds the recognisable spots of a picture: corners, each with a 128-bit fingerprint of
/// the patch around it. A crop keeps the spots that lie inside it, wherever it was cut and
/// however it was resized afterwards, which a hash of the whole picture does not survive.
/// <para>
/// The picture is looked at at several sizes, each about a quarter smaller than the last,
/// because a crop shows its part of the scene larger than the original does: a spot found
/// in the full-size view of the original turns up in one of the reduced views of the crop.
/// </para>
/// </summary>
public static class CropFeatures
{
    /// <summary>Longest side, in pixels, of the picture the spots are found in.</summary>
    public const int WorkSize = 192;

    /// <summary>How many sizes the picture is looked at.</summary>
    public const int Levels = 6;

    /// <summary>
    /// A corner is kept only if it is the strongest within this many pixels, which spreads the
    /// spots out and, unlike the best of each square of a grid, picks the same ones wherever
    /// the picture's edges fall.
    /// </summary>
    private const int Spacing = 5;

    /// <summary>The fingerprint looks this many pixels out from the spot.</summary>
    private const int PatchRadius = 9;

    /// <summary>Corner strength below which a spot is too faint to turn up reliably again.</summary>
    private const float MinResponse = 2000f;

    private const int Bits = 128;

    /// <summary>The pairs of points whose brightness is compared, one pair per fingerprint bit.</summary>
    private static readonly (sbyte X1, sbyte Y1, sbyte X2, sbyte Y2)[] Pairs = CreatePairs();

    /// <summary>How much smaller than the work picture the view at <paramref name="level"/> is.</summary>
    public static double ScaleOf(int level) => Math.Pow(2, level / 3.0);

    public static CropFeature[] Extract(GrayImage work)
    {
        var features = new List<CropFeature>(320);
        for (int level = 0; level < Levels; level++)
        {
            double scale = ScaleOf(level);
            int width = (int)Math.Round(work.Width / scale), height = (int)Math.Round(work.Height / scale);
            if (Math.Min(width, height) < 2 * PatchRadius + 2 * Spacing)
            {
                break;
            }
            var view = level == 0 ? work : work.Resize(width, height);
            ExtractLevel(view, (byte)level, (float)work.Width / width, (float)work.Height / height, features);
        }
        return features.ToArray();
    }

    private static void ExtractLevel(GrayImage view, byte level, float scaleX, float scaleY, List<CropFeature> features)
    {
        int width = view.Width, height = view.Height;
        // Lightly smoothed, for both the corner measure and the fingerprints: enough to steady them against noise.
        var soft = view.BoxBlur(1);

        // Harris corner strength: how much the brightness changes in every direction at once.
        var xx = new GrayImage(width, height);
        var yy = new GrayImage(width, height);
        var xy = new GrayImage(width, height);
        for (int y = 1; y < height - 1; y++)
        {
            for (int x = 1; x < width - 1; x++)
            {
                float dx = (soft[x + 1, y] - soft[x - 1, y]) / 2, dy = (soft[x, y + 1] - soft[x, y - 1]) / 2;
                int i = y * width + x;
                xx.Pixels[i] = dx * dx;
                yy.Pixels[i] = dy * dy;
                xy.Pixels[i] = dx * dy;
            }
        }
        xx = xx.BoxBlur(2);
        yy = yy.BoxBlur(2);
        xy = xy.BoxBlur(2);
        var response = new float[width * height];
        for (int i = 0; i < response.Length; i++)
        {
            float a = xx.Pixels[i] * 25, b = yy.Pixels[i] * 25, c = xy.Pixels[i] * 25;
            float trace = a + b;
            response[i] = a * b - c * c - 0.05f * trace * trace;
        }

        var peaks = new List<int>();
        for (int y = PatchRadius; y < height - PatchRadius; y++)
        {
            for (int x = PatchRadius; x < width - PatchRadius; x++)
            {
                int i = y * width + x;
                float r = response[i];
                if (r >= MinResponse && IsStrongestNearby(response, width, height, x, y))
                {
                    peaks.Add(i);
                }
            }
        }

        foreach (int i in peaks)
        {
            int x = i % width, y = i / width;
            ulong low = 0, high = 0;
            for (int bit = 0; bit < Bits; bit++)
            {
                var (x1, y1, x2, y2) = Pairs[bit];
                if (soft[x + x1, y + y1] < soft[x + x2, y + y2])
                {
                    if (bit < 64) low |= 1UL << bit; else high |= 1UL << (bit - 64);
                }
            }
            features.Add(new CropFeature((x + 0.5f) * scaleX - 0.5f, (y + 0.5f) * scaleY - 0.5f, level, low, high));
        }
    }

    private static bool IsStrongestNearby(float[] response, int width, int height, int x, int y)
    {
        float r = response[y * width + x];
        int top = Math.Max(0, y - Spacing), bottom = Math.Min(height - 1, y + Spacing);
        int left = Math.Max(0, x - Spacing), right = Math.Min(width - 1, x + Spacing);
        for (int v = top; v <= bottom; v++)
        {
            int row = v * width;
            for (int u = left; u <= right; u++)
            {
                // Of two equal peaks the earlier one wins, so exactly one is kept.
                float other = response[row + u];
                if (other > r || (other == r && row + u < y * width + x))
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// A fixed, arbitrary set of point pairs inside the patch: at least 3 pixels apart, so
    /// that noise does not decide the comparison, and at most 8, so that a bit records local
    /// detail. Pairs reaching right across the patch mostly record which way it shades, and
    /// then every patch on a similar edge gets the same fingerprint. Generated the same way
    /// on every run: stored fingerprints must stay comparable.
    /// </summary>
    private static (sbyte, sbyte, sbyte, sbyte)[] CreatePairs()
    {
        var pairs = new (sbyte, sbyte, sbyte, sbyte)[Bits];
        uint state = 0x2545F491;
        int Next(int range)
        {
            state = state * 1664525 + 1013904223;
            return (int)((state >> 8) % (uint)range);
        }
        (int X, int Y) Point()
        {
            while (true)
            {
                int x = Next(2 * PatchRadius + 1) - PatchRadius, y = Next(2 * PatchRadius + 1) - PatchRadius;
                if (x * x + y * y <= PatchRadius * PatchRadius)
                {
                    return (x, y);
                }
            }
        }
        for (int i = 0; i < Bits;)
        {
            var a = Point();
            var b = Point();
            int dx = a.X - b.X, dy = a.Y - b.Y;
            if (dx * dx + dy * dy is >= 9 and <= 64)
            {
                pairs[i++] = ((sbyte)a.X, (sbyte)a.Y, (sbyte)b.X, (sbyte)b.Y);
            }
        }
        return pairs;
    }

    public static int Distance(in CropFeature a, in CropFeature b) => BitOperations.PopCount(a.Low ^ b.Low) + BitOperations.PopCount(a.High ^ b.High);
}
