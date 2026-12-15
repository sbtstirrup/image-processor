using SkiaSharp;
using Windows.Media.Editing;
using Windows.Storage;

namespace ImageProcessor.Imaging;

/// <summary>Basic properties of a video plus one decoded frame.</summary>
public sealed record VideoFrame(SKBitmap Frame, TimeSpan Duration, int Width, int Height, double FramesPerSecond) : IDisposable
{
    public void Dispose() => Frame.Dispose();
}

/// <summary>Several frames of one video, in the order asked for; an entry is null where that frame could not be decoded.</summary>
public sealed record VideoFrames(SKBitmap?[] Frames, TimeSpan Duration, int Width, int Height) : IDisposable
{
    public void Dispose()
    {
        foreach (var frame in Frames)
        {
            frame?.Dispose();
        }
    }
}

/// <summary>
/// Reads video metadata and extracts single frames through Windows Media Foundation
/// (via the WinRT media editing API), so it uses the codecs installed on the machine
/// and needs no bundled decoder. H.264 is built in; HEVC needs the Windows extension.
/// </summary>
public static class VideoDecoder
{
    /// <summary>
    /// Decodes the frame at <paramref name="position"/> (0 = start, 1 = end) of the
    /// video, downscaled so its longest side is at most <paramref name="maxDimension"/>.
    /// Returns null if the file cannot be opened as a video.
    /// </summary>
    public static async Task<VideoFrame?> GetFrameAsync(string path, double position = 0.5, int maxDimension = 0, CancellationToken cancellationToken = default)
    {
        MediaClip clip;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            clip = await MediaClip.CreateFromFileAsync(file);
        }
        catch (Exception)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var duration = clip.OriginalDuration;
        Windows.Media.MediaProperties.VideoEncodingProperties properties;
        try
        {
            properties = clip.GetVideoEncodingProperties();
        }
        catch (Exception)
        {
            // A file with sound and no picture opens as a clip but has no video properties.
            return null;
        }
        int width = (int)properties.Width;
        int height = (int)properties.Height;
        double fps = properties.FrameRate.Denominator == 0 ? 0 : (double)properties.FrameRate.Numerator / properties.FrameRate.Denominator;

        if (width <= 0 || height <= 0 || duration <= TimeSpan.Zero)
        {
            return null;
        }

        int scaledWidth = 0, scaledHeight = 0;
        if (maxDimension > 0 && Math.Max(width, height) > maxDimension)
        {
            double scale = (double)maxDimension / Math.Max(width, height);
            scaledWidth = Math.Max(1, (int)Math.Round(width * scale));
            scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
        }

        var composition = new MediaComposition();
        composition.Clips.Add(clip);
        // Requesting exactly the end time fails, so stop a frame short of it.
        long frameTicks = fps > 0 ? (long)(TimeSpan.TicksPerSecond / fps) : TimeSpan.TicksPerSecond / 30;
        long lastTicks = Math.Max(0, duration.Ticks - frameTicks);
        var time = TimeSpan.FromTicks(Math.Min(lastTicks, (long)(duration.Ticks * Math.Clamp(position, 0, 1))));

        SKBitmap? bitmap;
        try
        {
            using var imageStream = await composition.GetThumbnailAsync(time, scaledWidth, scaledHeight, VideoFramePrecision.NearestFrame);
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = imageStream.AsStreamForRead();
            bitmap = SKBitmap.Decode(stream);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        if (bitmap is null)
        {
            return null;
        }

        if (bitmap.ColorType != SKColorType.Bgra8888 || bitmap.AlphaType != SKAlphaType.Premul)
        {
            var converted = bitmap.Copy(SKColorType.Bgra8888);
            bitmap.Dispose();
            if (converted is null)
            {
                return null;
            }
            bitmap = converted;
        }

        return new VideoFrame(bitmap, duration, width, height, fps);
    }

    /// <summary>
    /// Decodes the frames at <paramref name="positions"/> (0 = start, 1 = end), opening the
    /// video once, each downscaled so its longest side is at most <paramref name="maxDimension"/>.
    /// Returns null if the file cannot be opened as a video.
    /// </summary>
    public static async Task<VideoFrames?> GetFramesAsync(string path, IReadOnlyList<double> positions, int maxDimension = 0, CancellationToken cancellationToken = default)
    {
        MediaClip clip;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            clip = await MediaClip.CreateFromFileAsync(file);
        }
        catch (Exception)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var duration = clip.OriginalDuration;
        Windows.Media.MediaProperties.VideoEncodingProperties properties;
        try
        {
            properties = clip.GetVideoEncodingProperties();
        }
        catch (Exception)
        {
            // A file with sound and no picture opens as a clip but has no video properties.
            return null;
        }
        int width = (int)properties.Width;
        int height = (int)properties.Height;
        double fps = properties.FrameRate.Denominator == 0 ? 0 : (double)properties.FrameRate.Numerator / properties.FrameRate.Denominator;
        if (width <= 0 || height <= 0 || duration <= TimeSpan.Zero)
        {
            return null;
        }

        int scaledWidth = 0, scaledHeight = 0;
        if (maxDimension > 0 && Math.Max(width, height) > maxDimension)
        {
            double scale = (double)maxDimension / Math.Max(width, height);
            scaledWidth = Math.Max(1, (int)Math.Round(width * scale));
            scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
        }

        var composition = new MediaComposition();
        composition.Clips.Add(clip);
        long frameTicks = fps > 0 ? (long)(TimeSpan.TicksPerSecond / fps) : TimeSpan.TicksPerSecond / 30;
        long lastTicks = Math.Max(0, duration.Ticks - frameTicks);

        var frames = new SKBitmap?[positions.Count];
        for (int i = 0; i < positions.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var time = TimeSpan.FromTicks(Math.Min(lastTicks, (long)(duration.Ticks * Math.Clamp(positions[i], 0, 1))));
            try
            {
                using var imageStream = await composition.GetThumbnailAsync(time, scaledWidth, scaledHeight, VideoFramePrecision.NearestFrame);
                using var stream = imageStream.AsStreamForRead();
                frames[i] = SKBitmap.Decode(stream);
            }
            catch (Exception)
            {
                frames[i] = null;
            }
        }
        return new VideoFrames(frames, duration, width, height);
    }

    /// <summary>Formats a duration as m:ss or h:mm:ss.</summary>
    public static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss") : duration.ToString(@"m\:ss");

    /// <summary>Draws a translucent caption bar with the video's duration and size onto the frame.</summary>
    public static void DrawCaption(VideoFrame video)
    {
        var frame = video.Frame;
        using var canvas = new SKCanvas(frame);
        float barHeight = Math.Clamp(frame.Height * 0.06f, 22, 48);
        using var barPaint = new SKPaint { Color = new SKColor(0, 0, 0, 150) };
        canvas.DrawRect(0, frame.Height - barHeight, frame.Width, barHeight, barPaint);

        using var typeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var font = new SKFont(typeface, barHeight * 0.55f) { Edging = SKFontEdging.SubpixelAntialias };
        using var textPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        string caption = $"VIDEO  {FormatDuration(video.Duration)}   {video.Width}x{video.Height}" + (video.FramesPerSecond > 0 ? $"   {video.FramesPerSecond:0.#} fps" : "");
        canvas.DrawText(caption, barHeight * 0.4f, frame.Height - barHeight * 0.3f, SKTextAlign.Left, font, textPaint);
    }
}
