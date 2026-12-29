using ImageProcessor.Imaging;

namespace ImageProcessor.Analysis;

/// <summary>How surely a file in a duplicate group is a copy of the group's best file.</summary>
public enum Sameness
{
    /// <summary>Not compared (a video that is not an exact copy, or a file that would not decode), or visibly not the same.</summary>
    Differs,
    /// <summary>
    /// The same camera file, going by its picture data, but the two do not show the same
    /// thing all over: one of them is damaged, or was rebuilt after damage.
    /// </summary>
    SameData,
    /// <summary>Nothing to tell them apart by eye: the same picture saved again, smaller or more compressed.</summary>
    LooksSame,
    /// <summary>The same bytes, or the same pixels.</summary>
    Identical,
}

/// <summary>
/// A picture reduced to a <see cref="Size"/> x <see cref="Size"/> grid of brightness and
/// colour, whatever its shape, for comparing two files that the hashes already call alike.
/// The hashes work on a 32 x 32 grey grid and so pass two frames of a burst; this is fine
/// enough to see that somebody moved.
/// </summary>
public sealed class PictureLook
{
    public const int Size = 128;

    /// <summary>Longest side to decode to. Above the grid size, so each cell averages several pixels.</summary>
    public const int DecodeSize = 1024;

    private PictureLook(float[] luma, float[] blue, float[] red, double aspect, bool complete, int width, int height)
    {
        Width = width;
        Height = height;
        Luma = luma;
        Blue = blue;
        Red = red;
        Aspect = aspect;
        Complete = complete;
    }

    public float[] Luma { get; }

    /// <summary>Blue-difference colour (Cb), around zero.</summary>
    public float[] Blue { get; }

    /// <summary>Red-difference colour (Cr), around zero.</summary>
    public float[] Red { get; }

    /// <summary>Width over height, the way up the picture is shown.</summary>
    public double Aspect { get; }

    /// <summary>The picture's own size in pixels, as stored.</summary>
    public int Width { get; }

    public int Height { get; }

    /// <summary>Whether the whole picture was there to decode. False for a raw file, which is judged by its preview.</summary>
    public bool Complete { get; }

    /// <summary>Null if the file cannot be decoded.</summary>
    public static PictureLook? Read(string path, CancellationToken cancellationToken = default)
    {
        using var decoded = ImageDecoder.Decode(path, DecodeSize, out bool complete, cancellationToken);
        return From(decoded, complete, ImageDecoder.GetInfo(path) is { } info ? (info.Width, info.Height) : null);
    }

    /// <summary>As <see cref="Read(string, CancellationToken)"/>, for a picture held in memory in a format SkiaSharp reads.</summary>
    public static PictureLook? Read(byte[] encoded)
    {
        using var decoded = ImageDecoder.Decode(encoded, DecodeSize, out bool complete);
        var bounds = SkiaSharp.SKBitmap.DecodeBounds(encoded);
        return From(decoded, complete, bounds.Width > 0 ? (bounds.Width, bounds.Height) : null);
    }

    private static PictureLook? From(SkiaSharp.SKBitmap? decoded, bool complete, (int Width, int Height)? info)
    {
        if (decoded is null || decoded.Width < 1 || decoded.Height < 1)
        {
            return null;
        }
        using var converted = decoded.ColorType == SkiaSharp.SKColorType.Bgra8888 ? null : decoded.Copy(SkiaSharp.SKColorType.Bgra8888);
        var bitmap = converted ?? decoded;

        // Each cell is the exact average of the area it covers, part pixels included: a copy at
        // another size is decoded to different dimensions, and cells cut on whole pixels
        // would sit up to half a pixel away from where the other picture's cells are.
        int width = bitmap.Width, height = bitmap.Height, rowBytes = bitmap.RowBytes;
        var pixels = bitmap.GetPixelSpan();
        var luma = new GrayImage(width, height);
        var blue = new GrayImage(width, height);
        var red = new GrayImage(width, height);
        for (int y = 0; y < height; y++)
        {
            int offset = y * rowBytes, i = y * width;
            for (int x = 0; x < width; x++, offset += 4, i++)
            {
                float b = pixels[offset], r = pixels[offset + 2];
                float level = 0.114f * b + 0.587f * pixels[offset + 1] + 0.299f * r;
                luma.Pixels[i] = level;
                blue.Pixels[i] = 0.564f * (b - level);
                red.Pixels[i] = 0.713f * (r - level);
            }
        }
        return new PictureLook(luma.Resize(Size, Size).Pixels, blue.Resize(Size, Size).Pixels, red.Resize(Size, Size).Pixels, (double)width / height, complete,
            info?.Width ?? width, info?.Height ?? height);
    }

    private double? _contrast;

    /// <summary>How far brightness spreads over the frame: its standard deviation, in levels.</summary>
    public double Contrast
    {
        get
        {
            if (_contrast is not { } contrast)
            {
                double sum = 0, squares = 0;
                foreach (float level in Luma)
                {
                    sum += level;
                    squares += (double)level * level;
                }
                double mean = sum / Luma.Length;
                _contrast = contrast = Math.Sqrt(Math.Max(0, squares / Luma.Length - mean * mean));
            }
            return contrast;
        }
    }

    private float[]? _softLuma;

    /// <summary>Brightness with each cell averaged with its eight neighbours.</summary>
    private float[] SoftLuma => _softLuma ??= Soften(Luma);

    private static float[] Soften(float[] cells)
    {
        var result = new float[cells.Length];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float sum = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int row = Math.Clamp(y + dy, 0, Size - 1) * Size;
                    sum += cells[row + Math.Max(x - 1, 0)] + cells[row + x] + cells[row + Math.Min(x + 1, Size - 1)];
                }
                result[y * Size + x] = sum / 9;
            }
        }
        return result;
    }

    /// <summary>
    /// How this picture differs from <paramref name="other"/>, cell by cell. Two files of
    /// the same size in pixels are compared as they are. A copy at another size went through
    /// somebody's way of shrinking a picture, which leaves fine detail a little different, so
    /// there brightness is compared after averaging each cell with its neighbours.
    /// </summary>
    public LookDifference CompareTo(PictureLook other) =>
        CompareTo(other, soften: !(Width == other.Width && Height == other.Height) && !(Width == other.Height && Height == other.Width));

    public LookDifference CompareTo(PictureLook other, bool soften)
    {
        var mine = soften ? SoftLuma : Luma;
        var theirs = soften ? other.SoftLuma : other.Luma;
        const int block = Size / LookDifference.BlocksAcross;
        double total = 0, colour = 0, worstBlock = 0, peak = 0, likeness = 1;
        bool same = true;
        for (int by = 0; by < Size; by += block)
        {
            for (int bx = 0; bx < Size; bx += block)
            {
                double sum = 0, sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
                for (int y = by; y < by + block; y++)
                {
                    for (int x = bx; x < bx + block; x++)
                    {
                        int i = y * Size + x;
                        double a = mine[i], b = theirs[i];
                        sum += Math.Abs(a - b);
                        peak = Math.Max(peak, Math.Abs(a - b));
                        sa += a;
                        sb += b;
                        saa += a * a;
                        sbb += b * b;
                        sab += a * b;
                        colour += Math.Abs(Blue[i] - other.Blue[i]) + Math.Abs(Red[i] - other.Red[i]);
                        same &= Luma[i] == other.Luma[i] && Blue[i] == other.Blue[i] && Red[i] == other.Red[i];
                    }
                }
                const int n = block * block;
                total += sum;
                worstBlock = Math.Max(worstBlock, sum / n);

                // Shape, apart from level: only where there is something to see in one of them.
                double va = saa / n - sa / n * (sa / n), vb = sbb / n - sb / n * (sb / n);
                if (Math.Max(va, vb) >= LookDifference.DetailVariance)
                {
                    double r = va <= 0 || vb <= 0 ? 0 : (sab / n - sa / n * (sb / n)) / Math.Sqrt(va * vb);
                    likeness = Math.Min(likeness, r);
                }
            }
        }
        const int cells = Size * Size;
        return new LookDifference(same, total / cells, worstBlock, peak, colour / (2 * cells), likeness, Math.Abs(Aspect / other.Aspect - 1),
            Math.Min(Contrast, other.Contrast), soften);
    }
}

/// <summary>
/// What separates two pictures: brightness difference averaged over the frame
/// (<paramref name="Mean"/>), over the worst of the <see cref="BlocksAcross"/> x
/// <see cref="BlocksAcross"/> blocks (<paramref name="Block"/>) and in the worst single cell
/// (<paramref name="Peak"/>), in levels of 255; colour difference likewise; the lowest
/// correlation of any block with detail in it; and how far the shapes are apart.
/// <paramref name="Contrast"/> is the brightness spread of the flatter picture;
/// <paramref name="Softened"/> says the brightness figures are of the softened pictures.
/// </summary>
public readonly record struct LookDifference(bool None, double Mean, double Block, double Peak, double Colour, double Likeness, double ShapeGap, double Contrast, bool Softened)
{
    public const int BlocksAcross = 16;

    /// <summary>Brightness variance (levels squared) from which a block counts as having detail.</summary>
    public const double DetailVariance = 16;

    public const double MinLikeness = 0.985;
    public const double MaxShapeGap = 0.01;

    /// <summary>
    /// True when nothing tells the two apart by eye. Saving a picture again, smaller or more
    /// compressed, stays inside every limit (measured: JPEG quality 40 at the same size gives
    /// a mean of 0.5, a worst block of 1.1 and a worst cell of 1.9; a quarter-size copy 0.8,
    /// 1.4 and 3.5 softened; the limits sit a little above those). A second frame of a burst,
    /// a crop, a filter, a brightness change of a few per cent or a caption breaks at least one.
    /// </summary>
    public bool Slight => ShapeGap <= MaxShapeGap && Likeness >= MinLikeness
        && (Softened
            ? Mean <= 1 * Allowance && Block <= 1.5 * Allowance && Peak <= 3 * Allowance && Colour <= 1 * Allowance
            : Mean <= 0.75 * Allowance && Block <= 1.5 * Allowance && Peak <= 3 * Allowance && Colour <= 1 * Allowance);

    /// <summary>Contrast from which the limits apply in full.</summary>
    public const double FullContrast = 32;

    /// <summary>
    /// The share of the limits a dim or flat picture gets. What saving a picture
    /// again changes shrinks with its contrast; what moves between two frames of a nearly
    /// black scene is small in levels however plain it is to see once the screen is turned up.
    /// </summary>
    public double Allowance => Math.Clamp(Contrast / FullContrast, 0.25, 1);
}

/// <summary>Decides whether two files the hashes call alike are the same picture to look at.</summary>
public static class CopyComparer
{
    /// <summary>
    /// Bytes of picture data two JPEGs must share from its start to be the same camera file.
    /// Two exposures never agree for more than a few bytes.
    /// </summary>
    public const int SharedData = 64 * 1024;

    /// <summary>
    /// How <paramref name="other"/> compares with <paramref name="best"/>. Either may be null
    /// (could not be decoded). Only pictures that are both whole can look the same; two that
    /// do not are still the same camera file when their picture data begins alike.
    /// </summary>
    public static Sameness Compare(string bestPath, PictureLook? best, string otherPath, PictureLook? other)
    {
        if (best is not null && other is not null && best.Complete && other.Complete)
        {
            var difference = best.CompareTo(other);
            if (difference.None && difference.ShapeGap <= LookDifference.MaxShapeGap)
            {
                return Sameness.Identical;
            }
            if (difference.Slight)
            {
                return Sameness.LooksSame;
            }
        }
        return SharedPictureData(bestPath, otherPath) >= SharedData ? Sameness.SameData : Sameness.Differs;
    }

    /// <summary>
    /// How many bytes of compressed picture data two JPEG files have in common, counted from
    /// where it starts in each (their headers may differ). Zero if either is not a JPEG.
    /// </summary>
    public static int SharedPictureData(string a, string b, int limit = 4 * SharedData)
    {
        try
        {
            if (!DamageAnalyser.IsJpegName(a) || !DamageAnalyser.IsJpegName(b))
            {
                return 0;
            }
            var first = PictureData(a, limit);
            var second = PictureData(b, limit);
            return first.AsSpan().CommonPrefixLength(second);
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>The first <paramref name="limit"/> bytes after a JPEG's start-of-scan header; empty if there is none.</summary>
    private static byte[] PictureData(string path, int limit)
    {
        using var stream = File.OpenRead(path);
        Span<byte> head = stackalloc byte[4];
        if (stream.Read(head[..2]) != 2 || head[0] != 0xFF || head[1] != 0xD8)
        {
            return [];
        }
        while (stream.Read(head) == 4 && head[0] == 0xFF)
        {
            int length = (head[2] << 8) | head[3];
            if (length < 2)
            {
                break;
            }
            if (head[1] == 0xDA)
            {
                stream.Seek(length - 2, SeekOrigin.Current);
                var data = new byte[limit];
                int read = stream.ReadAtLeast(data, limit, throwOnEndOfStream: false);
                return read == limit ? data : data[..read];
            }
            stream.Seek(length - 2, SeekOrigin.Current);
        }
        return [];
    }
}
