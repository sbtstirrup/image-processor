using ImageProcessor.Imaging;
using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

/// <summary>
/// What the blur check measured of every file: its <see cref="Focus"/>, which decides
/// whether it is blurry, and its overall sharpness, which the lists show and which ranks
/// copies of the same picture. Which files count as blurry is decided at display time
/// against the current limit, so changing the limit does not require re-analysing.
/// </summary>
public sealed record BlurReport(
    IReadOnlyDictionary<ImageFile, double> Sharpness,
    IReadOnlyDictionary<ImageFile, Focus> Focus,
    int FilesAnalysed,
    int FilesUndecodable)
{
    /// <summary>
    /// True when even the sharpest part of the picture is blurred by <paramref name="limit"/>
    /// or more. A picture too dark or plain to judge is never blurry.
    /// </summary>
    public bool IsBlurry(ImageFile file, double limit) =>
        Focus.TryGetValue(file, out var focus) && focus.Known && focus.Spread >= limit;

    public int CountBlurry(double limit) => Focus.Values.Count(f => f.Known && f.Spread >= limit);

    /// <summary>Pictures with too little in them to say whether they are in focus.</summary>
    public int CountUnjudged() => Focus.Values.Count(f => !f.Known);

    /// <summary>The blurry files, blurriest first.</summary>
    public List<ImageFile> Blurry(double limit) =>
        [.. Focus.Where(kv => kv.Value.Known && kv.Value.Spread >= limit).OrderByDescending(kv => kv.Value.Spread).Select(kv => kv.Key)];

    /// <summary>Returns the report with <paramref name="file"/> removed (e.g. after deletion).</summary>
    public BlurReport Without(ImageFile file)
    {
        if (!Sharpness.ContainsKey(file) && !Focus.ContainsKey(file))
        {
            return this with { FilesAnalysed = Math.Max(0, FilesAnalysed - 1), FilesUndecodable = Math.Max(0, FilesUndecodable - 1) };
        }

        var sharpness = new Dictionary<ImageFile, double>(Sharpness);
        sharpness.Remove(file);
        var focus = new Dictionary<ImageFile, Focus>(Focus);
        focus.Remove(file);
        return new BlurReport(sharpness, focus, Math.Max(0, FilesAnalysed - 1), FilesUndecodable);
    }
}

/// <summary>
/// Measures every image twice over. Its focus (see <see cref="FocusMeasure"/>) is how
/// blurred the sharpest part of it is, and is what makes a picture blurry: a subject in focus
/// before a blurred background is not. Its sharpness is the variance of the Laplacian over
/// the whole frame (see <see cref="ImageQuality.LaplacianVariance"/>), which depends on what
/// the picture is of and so only compares versions of the same picture.
/// </summary>
public sealed class BlurDetector
{
    /// <summary>
    /// Default limit: the spread, in pixels of a <see cref="FocusMeasure.DecodeSize"/> px
    /// decode, from which a picture counts as blurry. Edges twice as wide as a picture in
    /// focus has them: plain to see at any size the picture is shown at.
    /// </summary>
    public const double DefaultLimit = 5;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    public Task<BlurReport> AnalyseAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => Analyse(files, progress, cancellationToken), cancellationToken);
    }

    /// <summary>The focus of <paramref name="file"/>, remembered between runs; null if it cannot be decoded.</summary>
    public static Focus? MeasureFocus(ImageFile file, CancellationToken cancellationToken = default) =>
        AnalysisCache.Shared.GetOrCompute<Focus?>(file, AnalysisCache.Focus, () =>
        {
            using var bitmap = ImageDecoder.Decode(file.Path, FocusMeasure.DecodeSize, out bool complete, cancellationToken);
            if (complete)
            {
                ReadabilityChecker.NoteDecoded(file);
            }
            return bitmap is null ? null : FocusMeasure.Measure(bitmap);
        });

    private BlurReport Analyse(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        int n = files.Count;
        var scores = new double?[n];
        var focuses = new Focus?[n];
        int completed = 0;

        Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken }, i =>
        {
            try
            {
                focuses[i] = MeasureFocus(files[i], cancellationToken);
                scores[i] = ImageQuality.MeasureSharpness(files[i], cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                scores[i] = null;
                focuses[i] = null;
            }
            progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), n));
        });

        cancellationToken.ThrowIfCancellationRequested();

        var sharpness = new Dictionary<ImageFile, double>(n);
        var focus = new Dictionary<ImageFile, Focus>(n);
        int decoded = 0;
        for (int i = 0; i < n; i++)
        {
            if (scores[i] is { } s)
            {
                sharpness[files[i]] = s;
            }
            if (focuses[i] is { } f)
            {
                focus[files[i]] = f;
            }
            if (scores[i] is not null || focuses[i] is not null)
            {
                decoded++;
            }
        }

        return new BlurReport(sharpness, focus, n, n - decoded);
    }
}
