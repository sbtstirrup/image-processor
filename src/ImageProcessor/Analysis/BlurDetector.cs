using ImageProcessor.Imaging;
using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

/// <summary>
/// Sharpness of every analysed file. Which files count as blurry is decided at
/// display time against the current threshold, so changing the threshold does
/// not require re-analysing.
/// </summary>
public sealed record BlurReport(IReadOnlyDictionary<ImageFile, double> Sharpness, int FilesAnalysed, int FilesUndecodable)
{
    public bool IsBlurry(ImageFile file, double threshold) =>
        Sharpness.TryGetValue(file, out var s) && s < threshold;

    public int CountBlurry(double threshold) => Sharpness.Values.Count(s => s < threshold);

    /// <summary>Returns the report with <paramref name="file"/> removed (e.g. after deletion).</summary>
    public BlurReport Without(ImageFile file)
    {
        if (!Sharpness.ContainsKey(file))
        {
            return this with { FilesAnalysed = Math.Max(0, FilesAnalysed - 1), FilesUndecodable = Math.Max(0, FilesUndecodable - 1) };
        }

        var sharpness = new Dictionary<ImageFile, double>(Sharpness);
        sharpness.Remove(file);
        return new BlurReport(sharpness, Math.Max(0, FilesAnalysed - 1), FilesUndecodable);
    }
}

/// <summary>
/// Scores every image by variance of the Laplacian (see <see cref="ImageQuality.LaplacianVariance"/>)
/// on a 512 px decode. Low variance means few fine edges, i.e. a blurred photo.
/// Note the score is content-dependent: a sharp photo of a plain wall or sky also scores low.
/// </summary>
public sealed class BlurDetector
{
    /// <summary>Default sharpness threshold. Calibrated on 4032x3024 phone photos decoded at 512 px.</summary>
    public const double DefaultThreshold = 100;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    public Task<BlurReport> AnalyseAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => Analyse(files, progress, cancellationToken), cancellationToken);
    }

    private BlurReport Analyse(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        int n = files.Count;
        var scores = new double?[n];
        int completed = 0;

        Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken }, i =>
        {
            try
            {
                using var bitmap = ImageDecoder.Decode(files[i].Path, ImageQuality.DecodeSize, cancellationToken);
                scores[i] = bitmap is null ? null : ImageQuality.LaplacianVariance(bitmap);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                scores[i] = null;
            }
            progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), n));
        });

        cancellationToken.ThrowIfCancellationRequested();

        var sharpness = new Dictionary<ImageFile, double>(n);
        for (int i = 0; i < n; i++)
        {
            if (scores[i] is { } s)
            {
                sharpness[files[i]] = s;
            }
        }

        return new BlurReport(sharpness, n, n - sharpness.Count);
    }
}
