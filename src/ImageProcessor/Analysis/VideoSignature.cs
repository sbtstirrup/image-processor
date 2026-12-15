using ImageProcessor.Imaging;
using ImageProcessor.Scanning;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>
/// What is compared to tell whether two videos are the same recording: the length, and the
/// perceptual hashes of a few frames spread through it. A copy that was re-encoded, resized
/// or passed through a messaging app keeps both; its bytes, and so its SHA-256, do not survive.
/// </summary>
public sealed class VideoSignature
{
    /// <summary>Where in the video the compared frames are taken, as fractions of its length.</summary>
    public static readonly IReadOnlyList<double> Positions = [0.2, 0.5, 0.8];

    /// <summary>
    /// Frames with less contrast than this (standard deviation of brightness, 0 to 255) are
    /// left out: a black or blank frame hashes like every other black or blank frame.
    /// </summary>
    public const double MinContrast = 10;

    /// <summary>How many frames with something in them both videos need before they can be matched at all.</summary>
    public const int MinFrames = 2;

    /// <summary>Frames are hashed from a decode this many pixels on the longest side.</summary>
    private const int FrameSize = ImageSignature.DecodeSize;

    /// <summary>The stored form: see <see cref="AnalysisCache"/>. A null frame was blank or could not be decoded.</summary>
    public sealed record Data(long DurationTicks, int Width, int Height, ImageSignature.Data?[] Frames);

    private readonly ImageSignature?[] _frames;

    private VideoSignature(TimeSpan duration, int width, int height, ImageSignature?[] frames)
    {
        Duration = duration;
        Width = width;
        Height = height;
        _frames = frames;
    }

    public TimeSpan Duration { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The signature of <paramref name="file"/>, from the cache when the file is unchanged since it was last computed. Null if it cannot be opened as a video.</summary>
    public static VideoSignature? Compute(ImageFile file, CancellationToken cancellationToken = default)
    {
        var data = AnalysisCache.Shared.GetOrCompute(file, AnalysisCache.VideoSignature,
            () => Task.Run(() => ComputeAsync(file.Path, cancellationToken), cancellationToken).GetAwaiter().GetResult());
        return data is null || data.Frames.Length != Positions.Count
            ? null
            : new VideoSignature(TimeSpan.FromTicks(data.DurationTicks), data.Width, data.Height, data.Frames.Select(ImageSignature.FromData).ToArray());
    }

    private static async Task<Data?> ComputeAsync(string path, CancellationToken cancellationToken)
    {
        using var video = await VideoDecoder.GetFramesAsync(path, Positions, FrameSize, cancellationToken);
        if (video is null)
        {
            return null;
        }
        var frames = video.Frames
            .Select(frame => frame is not null && Contrast(frame) >= MinContrast ? ImageSignature.Compute(frame).ToData() : null)
            .ToArray();
        return new Data(video.Duration.Ticks, video.Width, video.Height, frames);
    }

    /// <summary>Standard deviation of brightness over the frame, 0 (one flat colour) to about 127.</summary>
    private static double Contrast(SKBitmap frame)
    {
        var grid = ImageSignature.ToGrayGrid(frame, 16, 16);
        double sum = 0, squares = 0;
        foreach (double value in grid)
        {
            sum += value;
            squares += value * value;
        }
        double mean = sum / grid.Length;
        return Math.Sqrt(Math.Max(0, squares / grid.Length - mean * mean));
    }

    /// <summary>
    /// Compares the frames both videos have something in. Null when the lengths differ by
    /// more than <paramref name="durationTolerance"/> allows or too few frames can be
    /// compared; otherwise the worst distance over the compared frames, so one frame that
    /// differs is enough to tell two recordings apart.
    /// </summary>
    public SignatureMatch? CompareTo(VideoSignature other, TimeSpan durationTolerance)
    {
        if ((Duration - other.Duration).Duration() > durationTolerance)
        {
            return null;
        }

        int compared = 0, difference = 0, frequency = 0;
        for (int i = 0; i < _frames.Length; i++)
        {
            if (_frames[i] is not { } mine || other._frames[i] is not { } theirs)
            {
                continue;
            }
            var match = mine.CompareUpright(theirs);
            difference = Math.Max(difference, match.DifferenceDistance);
            frequency = Math.Max(frequency, match.FrequencyDistance);
            compared++;
        }
        return compared >= MinFrames ? new SignatureMatch(difference, frequency, ImageTransform.None) : null;
    }
}
