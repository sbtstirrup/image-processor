using ImageProcessor.Imaging;
using ImageProcessor.Scanning;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>Signals used to decide whether an image is a screenshot rather than a photo.</summary>
public sealed record ScreenshotFeatures(
    SKEncodedImageFormat Format,
    int Width,
    int Height,
    bool HasCameraExif,
    string? Software,
    bool MatchesScreenSize,
    double FlatFraction,
    double HardEdgeFraction,
    double UniqueColourFraction)
{
    /// <summary>Longest side to decode to when measuring flatness. Close to native for phone screenshots.</summary>
    public const int DecodeSize = 1024;

    /// <summary>Flat fraction above which an image is a screenshot regardless of other signals.</summary>
    public const double StrongFlatThreshold = 0.50;

    /// <summary>Flat fraction needed when crisp edges (text, UI chrome) are also present.</summary>
    public const double FlatWithEdgesThreshold = 0.30;

    /// <summary>Flat fraction needed when crisp edges are present and the file also has no camera EXIF and a screen-sized frame.</summary>
    public const double FlatWithEdgesAndScreenThreshold = 0.20;

    /// <summary>Minimum hard-edge fraction that indicates rendered text or UI rather than a soft photographic edge.</summary>
    public const double HardEdgeThreshold = 0.01;

    public bool IsPng => Format == SKEncodedImageFormat.Png;

    private bool LooksGenerated => !HasCameraExif && (IsPng || MatchesScreenSize);

    /// <summary>
    /// Camera sensors add noise, so neighbouring pixels in a photo are almost never
    /// identical, and photo edges are soft. Rendered UI is mostly flat colour cut by
    /// crisp text and borders. Flatness alone misfires on photos with blown-out white
    /// or black backgrounds, so below the strong threshold we also require hard edges.
    /// Missing camera EXIF plus a screen-sized frame lowers the bar a little.
    /// </summary>
    public bool IsScreenshot =>
        FlatFraction >= StrongFlatThreshold
        || (HardEdgeFraction >= HardEdgeThreshold
            && FlatFraction >= (LooksGenerated ? FlatWithEdgesAndScreenThreshold : FlatWithEdgesThreshold));

    public string Describe()
    {
        var parts = new List<string> { $"{Format.ToString().ToUpperInvariant()} {Width}x{Height}" };
        if (MatchesScreenSize) parts.Add("screen size");
        parts.Add(HasCameraExif ? "camera EXIF" : "no camera EXIF");
        parts.Add($"{FlatFraction:P0} flat");
        parts.Add($"{HardEdgeFraction:P1} hard edges");
        return string.Join(", ", parts);
    }
}

public sealed record ScreenshotReport(IReadOnlyDictionary<ImageFile, ScreenshotFeatures> Features, int FilesAnalysed, int FilesUndecodable)
{
    public bool IsScreenshot(ImageFile file) => Features.TryGetValue(file, out var f) && f.IsScreenshot;

    public int CountScreenshots() => Features.Values.Count(f => f.IsScreenshot);

    /// <summary>Returns the report with <paramref name="file"/> removed (e.g. after deletion).</summary>
    public ScreenshotReport Without(ImageFile file)
    {
        if (!Features.ContainsKey(file))
        {
            return this with { FilesAnalysed = Math.Max(0, FilesAnalysed - 1), FilesUndecodable = Math.Max(0, FilesUndecodable - 1) };
        }

        var features = new Dictionary<ImageFile, ScreenshotFeatures>(Features);
        features.Remove(file);
        return new ScreenshotReport(features, Math.Max(0, FilesAnalysed - 1), FilesUndecodable);
    }
}

public sealed class ScreenshotDetector
{
    /// <summary>Common phone, tablet and desktop screen sizes (portrait form; either orientation matches).</summary>
    private static readonly HashSet<(int, int)> ScreenSizes =
    [
        // iPhone
        (640, 960), (640, 1136), (750, 1334), (1080, 1920), (1125, 2436), (1242, 2208), (1242, 2688),
        (828, 1792), (1170, 2532), (1284, 2778), (1179, 2556), (1290, 2796), (1206, 2622), (1320, 2868),
        // Android phones
        (720, 1280), (1080, 2340), (1080, 2400), (1080, 2220), (1440, 2560), (1440, 2960), (1440, 3040), (1440, 3200),
        // Tablets
        (768, 1024), (1536, 2048), (1620, 2160), (1640, 2360), (1668, 2224), (1668, 2388), (2048, 2732), (1600, 2560),
        // Desktops / laptops
        (768, 1366), (720, 1280), (800, 1280), (900, 1440), (900, 1600), (1080, 1920), (1200, 1920),
        (1440, 2560), (1600, 2560), (1800, 2880), (1440, 3440), (2160, 3840),
    ];

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    public static bool MatchesScreenSize(int width, int height) =>
        ScreenSizes.Contains((Math.Min(width, height), Math.Max(width, height)));

    /// <summary>Measures one file, or returns null if it cannot be decoded.</summary>
    public static ScreenshotFeatures? Measure(string path, CancellationToken cancellationToken = default)
    {
        if (ImageDecoder.GetInfo(path) is not { } info)
        {
            return null;
        }
        // Of the formats only Windows decodes, HEIC is the one phones produce; anything else
        // (TIFF) is left unmeasured, since there is no format name to report for it.
        string extension = Path.GetExtension(path);
        bool heif = extension.Equals(".heic", StringComparison.OrdinalIgnoreCase) || extension.Equals(".heif", StringComparison.OrdinalIgnoreCase);
        if (info.Format is null && !heif)
        {
            return null;
        }
        var format = info.Format ?? SKEncodedImageFormat.Heif;
        int width = info.Width, height = info.Height;

        var exif = format is SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Heif ? ExifReader.Read(path) : null;

        using var bitmap = ImageDecoder.Decode(path, ScreenshotFeatures.DecodeSize, cancellationToken);
        if (bitmap is null)
        {
            return null;
        }

        var (flat, hardEdges, uniqueColours) = MeasurePixels(bitmap);
        return new ScreenshotFeatures(
            format, width, height,
            exif?.LooksLikeCamera == true,
            exif?.Software,
            MatchesScreenSize(width, height),
            flat, hardEdges, uniqueColours);
    }

    /// <summary>Pixel-pair difference above which an edge counts as "hard" (crisp text/UI rather than a soft photo edge).</summary>
    private const int HardEdgeDelta = 64;

    /// <summary>
    /// Returns, over horizontally adjacent pixel pairs: the fraction that are exactly equal,
    /// the fraction that differ by at least <see cref="HardEdgeDelta"/> in some channel,
    /// and the number of distinct colours as a fraction of the pixel count.
    /// </summary>
    public static (double FlatFraction, double HardEdgeFraction, double UniqueColourFraction) MeasurePixels(SKBitmap bitmap)
    {
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            using var converted = bitmap.Copy(SKColorType.Bgra8888)
                ?? throw new InvalidOperationException("Could not convert bitmap to BGRA.");
            return MeasurePixels(converted);
        }

        int width = bitmap.Width;
        int height = bitmap.Height;
        if (width < 2 || height < 1)
        {
            return (0, 0, 0);
        }

        int rowBytes = bitmap.RowBytes;
        var pixels = bitmap.GetPixelSpan();
        var colours = new HashSet<int>();
        long same = 0, hard = 0;
        for (int y = 0; y < height; y++)
        {
            int offset = y * rowBytes;
            colours.Add(pixels[offset] | pixels[offset + 1] << 8 | pixels[offset + 2] << 16);
            for (int x = 1; x < width; x++, offset += 4)
            {
                int db = Math.Abs(pixels[offset] - pixels[offset + 4]);
                int dg = Math.Abs(pixels[offset + 1] - pixels[offset + 5]);
                int dr = Math.Abs(pixels[offset + 2] - pixels[offset + 6]);
                if ((db | dg | dr) == 0)
                {
                    same++;
                }
                else if (db >= HardEdgeDelta || dg >= HardEdgeDelta || dr >= HardEdgeDelta)
                {
                    hard++;
                }
                colours.Add(pixels[offset + 4] | pixels[offset + 5] << 8 | pixels[offset + 6] << 16);
            }
        }

        long pairs = (long)(width - 1) * height;
        return ((double)same / pairs, (double)hard / pairs, (double)colours.Count / ((long)width * height));
    }

    public Task<ScreenshotReport> AnalyseAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => Analyse(files, progress, cancellationToken), cancellationToken);
    }

    private ScreenshotReport Analyse(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        int n = files.Count;
        var results = new ScreenshotFeatures?[n];
        int completed = 0;

        Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken }, i =>
        {
            try
            {
                results[i] = AnalysisCache.Shared.GetOrCompute(files[i], AnalysisCache.Screenshot, () => Measure(files[i].Path, cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                results[i] = null;
            }
            progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), n));
        });

        cancellationToken.ThrowIfCancellationRequested();

        var features = new Dictionary<ImageFile, ScreenshotFeatures>(n);
        for (int i = 0; i < n; i++)
        {
            if (results[i] is { } f)
            {
                features[files[i]] = f;
            }
        }

        return new ScreenshotReport(features, n, n - features.Count);
    }
}
