using System.Text.RegularExpressions;
using ImageProcessor.Imaging;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>
/// Measures of an image used to rank duplicates. Ranking order: camera metadata
/// intact (the original, as opposed to an export or a messaging-app copy), then
/// more pixels, then an original-looking file name, then sharper, then larger
/// file (less compression).
/// </summary>
public sealed partial record ImageQuality(int Width, int Height, double Sharpness, long FileSize, bool HasCameraExif, int NameRank) : IComparable<ImageQuality>
{
    /// <summary>Longest side to decode to when measuring sharpness.</summary>
    public const int DecodeSize = 512;

    public long PixelCount => (long)Width * Height;

    /// <summary>The quality of <paramref name="file"/>, from the cache when the file is unchanged since it was last measured.</summary>
    public static ImageQuality? Measure(Scanning.ImageFile file, CancellationToken cancellationToken = default) =>
        AnalysisCache.Shared.GetOrCompute(file, AnalysisCache.Quality, () => Measure(file.Path, file.Length, cancellationToken));

    /// <summary>
    /// Sharpness alone (variance of the Laplacian on a <see cref="DecodeSize"/> px decode), cached
    /// the same way. Null if the file cannot be decoded.
    /// </summary>
    public static double? MeasureSharpness(Scanning.ImageFile file, CancellationToken cancellationToken = default) =>
        AnalysisCache.Shared.GetOrCompute<double?>(file, AnalysisCache.Sharpness, () =>
        {
            using var bitmap = ImageDecoder.Decode(file.Path, DecodeSize, out bool complete, cancellationToken);
            if (complete)
            {
                ReadabilityChecker.NoteDecoded(file);
            }
            return bitmap is null ? null : LaplacianVariance(bitmap);
        });

    /// <summary>Returns the quality of a file, or null if it cannot be decoded.</summary>
    public static ImageQuality? Measure(string path, long fileSize, CancellationToken cancellationToken = default)
    {
        if (ImageDecoder.GetInfo(path) is not { } info)
        {
            return null;
        }
        int width = info.Width, height = info.Height;

        using var bitmap = ImageDecoder.Decode(path, DecodeSize, cancellationToken);
        if (bitmap is null)
        {
            return null;
        }

        bool hasExif = ExifReader.Read(path)?.LooksLikeCamera == true;
        return new ImageQuality(width, height, LaplacianVariance(bitmap), fileSize, hasExif, RankName(path));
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

    /// <summary>
    /// 0 for a name a camera or phone would write (IMG_1234, DSC_0001, 20180420_164721, PXL_...),
    /// 1 for any other plain name, 2 for the bare number a file-recovery tool gives what it
    /// finds ("00001926[17]", "f1234567"), 3 for a name that marks a copy, an edit or a repair
    /// ("IMG_1234 (1)", "IMG_1234(1)", "Copy of ...", "... - Copy", "IMG_1234-edited", "IMG_1234~2", "IMG_1234_rebuilt").
    /// </summary>
    public static int RankName(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        if (CopyMarker().IsMatch(name))
        {
            return CopyName;
        }
        if (CameraName().IsMatch(name))
        {
            return 0;
        }
        return RecoveredName().IsMatch(name) ? 2 : 1;
    }

    /// <summary>The <see cref="NameRank"/> of a name that marks a copy, an edit or a repair.</summary>
    public const int CopyName = 3;

    [GeneratedRegex(@"^f?\d{6,}(\[\d+\]|_5B\d+_5D)?$", RegexOptions.IgnoreCase)]
    private static partial Regex RecoveredName();

    [GeneratedRegex(@"(\s?\(\d+\)$|^Copy of\s|\s-\s?Copy(\s\(\d+\))?$|[-_ ]\(?(edited|edit|copy|kopie)\)?$|~\d+$|_(rebuilt|restored|preview)$)", RegexOptions.IgnoreCase)]
    private static partial Regex CopyMarker();

    /// <summary>
    /// True for a name Restore Damaged Pictures gives the copies it writes ("..._rebuilt",
    /// "..._restored", "..._preview"): a picture put back together, cut short or taken from
    /// the camera's preview, never the original.
    /// </summary>
    public static bool IsRepairName(string path) => RepairMarker().IsMatch(Path.GetFileNameWithoutExtension(path));

    [GeneratedRegex(@"_(rebuilt|restored|preview)$", RegexOptions.IgnoreCase)]
    private static partial Regex RepairMarker();

    [GeneratedRegex(@"^(IMG|IMG_E|IMG_E|DSC|DSCN|DSCF|DSC_|PXL|MVIMG|P|_MG|DJI|GOPR|PANO|VID)[-_]?\d{3,}|^\d{8}[-_]\d{6}|^\d{4}-\d{2}-\d{2}[ _]\d{2}[.:_-]\d{2}", RegexOptions.IgnoreCase)]
    private static partial Regex CameraName();

    public int CompareTo(ImageQuality? other)
    {
        if (other is null) return 1;
        int c = HasCameraExif.CompareTo(other.HasCameraExif);
        if (c != 0) return c;
        c = PixelCount.CompareTo(other.PixelCount);
        if (c != 0) return c;
        c = other.NameRank.CompareTo(NameRank);
        if (c != 0) return c;
        c = Sharpness.CompareTo(other.Sharpness);
        if (c != 0) return c;
        return FileSize.CompareTo(other.FileSize);
    }

    /// <summary>Short reasons this copy ranks below a better one, for display; empty when there are none.</summary>
    public string DescribeWeaknesses()
    {
        var parts = new List<string>(2);
        if (!HasCameraExif) parts.Add("no camera metadata");
        if (NameRank == CopyName) parts.Add("copy-style name");
        return string.Join(", ", parts);
    }
}
