using ImageProcessor.Imaging;
using ImageProcessor.Scanning;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>Files the app cannot decode, with a reason for each.</summary>
public sealed record ReadabilityReport(IReadOnlyDictionary<ImageFile, string> Problems, int FilesAnalysed)
{
    public bool IsUnreadable(ImageFile file) => Problems.ContainsKey(file);

    /// <summary>Returns the report with <paramref name="file"/> removed (e.g. after deletion).</summary>
    public ReadabilityReport Without(ImageFile file)
    {
        if (!Problems.ContainsKey(file))
        {
            return this with { FilesAnalysed = Math.Max(0, FilesAnalysed - 1) };
        }

        var problems = new Dictionary<ImageFile, string>(Problems);
        problems.Remove(file);
        return new ReadabilityReport(problems, Math.Max(0, FilesAnalysed - 1));
    }

    /// <summary>Returns the report with more problems added; a file already listed keeps its reason.</summary>
    public ReadabilityReport With(IEnumerable<KeyValuePair<ImageFile, string>> more)
    {
        var problems = new Dictionary<ImageFile, string>(Problems);
        foreach (var (file, reason) in more)
        {
            problems.TryAdd(file, reason);
        }
        return this with { Problems = problems };
    }
}

/// <summary>
/// Tries to decode every file the way the viewer does and records why any fail:
/// an unsupported container, empty or corrupt data, truncation, or for videos a
/// container or codec Media Foundation cannot open.
/// <para>
/// An image is decoded small, which for a JPEG still means reading all of it; what is saved
/// is doing that twice, see <see cref="NoteDecoded"/>. A video has one frame decoded by
/// <see cref="VideoProbe"/>.
/// </para>
/// </summary>
public sealed class ReadabilityChecker
{
    /// <summary>Decode at a small size; this is a can-it-decode check, not a quality one.</summary>
    private const int ProbeSize = 64;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>Returns null when the file decodes, otherwise a short reason.</summary>
    public static Task<string?> ProbeAsync(ImageFile file, CancellationToken cancellationToken = default) =>
        file.IsVideo ? ProbeVideoAsync(file.Path, cancellationToken) : Task.Run(() => ProbeImage(file.Path, cancellationToken), cancellationToken);

    /// <summary>
    /// Records that another analysis has just decoded the whole of <paramref name="file"/>,
    /// which is all this check would find out by decoding it again. Hashing for duplicates
    /// and measuring sharpness both decode every image, so after either of them the images
    /// here cost nothing; only ones they could not decode completely are looked at again,
    /// to say what is wrong with them.
    /// </summary>
    public static void NoteDecoded(ImageFile file) =>
        AnalysisCache.Shared.GetOrCompute<string?>(file, AnalysisCache.Readability, () => null);

    /// <summary>Returns null when the image decodes, otherwise a short reason.</summary>
    public static string? ProbeImage(string path, CancellationToken cancellationToken = default)
    {
        var (head, length, openError) = ReadHead(path);
        if (openError is not null)
        {
            return openError;
        }
        if (length == 0)
        {
            return "Empty file";
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
        {
            // HEIC and TIFF go through Windows' own codecs, as the preview does.
            using var viaWindows = WicDecoder.Decode(path, ProbeSize, cancellationToken);
            if (viaWindows is not null)
            {
                return null;
            }
            return IdentifyContainer(head) switch
            {
                "HEIC" => "HEIC cannot be decoded (needs the HEIF Image and HEVC Video Extensions from the Microsoft Store)",
                { } container => $"{container} is not supported",
                null => "Not a recognised image format",
            };
        }

        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0)
        {
            return "Invalid dimensions";
        }

        cancellationToken.ThrowIfCancellationRequested();

        var scaled = codec.GetScaledDimensions((float)ProbeSize / Math.Max(info.Width, info.Height));
        var target = new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(target);
        var result = codec.GetPixels(target, bitmap.GetPixels());
        return result switch
        {
            SKCodecResult.Success => null,
            SKCodecResult.IncompleteInput => "Truncated: only part of the image can be shown",
            SKCodecResult.ErrorInInput => "Corrupt image data",
            _ => $"Decode failed ({result})",
        };
    }

    /// <summary>
    /// Returns null when the video opens and its middle frame decodes, otherwise a short reason.
    /// </summary>
    public static Task<string?> ProbeVideoAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => ProbeVideo(path, cancellationToken), cancellationToken);

    private static string? ProbeVideo(string path, CancellationToken cancellationToken)
    {
        var (head, length, openError) = ReadHead(path);
        if (openError is not null)
        {
            return openError;
        }
        if (length == 0)
        {
            return "Empty file";
        }

        cancellationToken.ThrowIfCancellationRequested();

        return VideoProbe.Probe(path) switch
        {
            VideoProbeResult.Decodes => null,
            VideoProbeResult.NotMedia => IdentifyContainer(head) is { } container && container != "ISO media"
                ? $"{container} container is not recognised as video"
                : "Not a recognised video format",
            VideoProbeResult.NoVideoStream => "No picture: the file holds sound only",
            _ => "Video codec is not supported or the file is corrupt",
        };
    }

    private static (byte[] Head, long Length, string? Error) ReadHead(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[16];
            int read = stream.Read(head, 0, head.Length);
            Array.Resize(ref head, read);
            return (head, stream.Length, null);
        }
        catch (Exception ex)
        {
            return ([], 0, $"Cannot open: {ex.Message}");
        }
    }

    /// <summary>Names containers Skia does not decode, from the file signature.</summary>
    private static string? IdentifyContainer(byte[] head)
    {
        if (head.Length >= 12 && head[4] == (byte)'f' && head[5] == (byte)'t' && head[6] == (byte)'y' && head[7] == (byte)'p')
        {
            var brand = System.Text.Encoding.ASCII.GetString(head, 8, 4);
            return brand switch
            {
                "heic" or "heix" or "hevc" or "hevx" or "mif1" or "msf1" => "HEIC",
                "avif" or "avis" => "AVIF",
                _ => "ISO media",
            };
        }

        if (head.Length >= 4 && ((head[0] == (byte)'I' && head[1] == (byte)'I' && head[2] == 42 && head[3] == 0)
                               || (head[0] == (byte)'M' && head[1] == (byte)'M' && head[2] == 0 && head[3] == 42)))
        {
            return "TIFF";
        }

        if (head.Length >= 4 && head[0] == (byte)'R' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'F')
        {
            return "RIFF container";
        }

        if (head.Length >= 2 && head[0] == (byte)'B' && head[1] == (byte)'M')
        {
            return "BMP variant";
        }

        return null;
    }

    public Task<ReadabilityReport> AnalyseAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => AnalyseCoreAsync(files, progress, cancellationToken), cancellationToken);
    }

    private async Task<ReadabilityReport> AnalyseCoreAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        int n = files.Count;
        var reasons = new string?[n];
        int completed = 0;

        await Parallel.ForAsync(0, n, new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken }, async (i, token) =>
        {
            try
            {
                reasons[i] = await AnalysisCache.Shared.GetOrComputeAsync(files[i], AnalysisCache.Readability, async () =>
                    files[i].IsVideo
                        ? await ProbeVideoAsync(files[i].Path, token)
                        : ProbeImage(files[i].Path, token),
                    // "Cannot open" may only mean the file was in use at the time.
                    store: reason => reason?.StartsWith("Cannot open", StringComparison.Ordinal) != true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                reasons[i] = $"Decode failed: {ex.Message}";
            }
            progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), n));
        });

        cancellationToken.ThrowIfCancellationRequested();

        var problems = new Dictionary<ImageFile, string>();
        for (int i = 0; i < n; i++)
        {
            if (reasons[i] is { } reason)
            {
                problems[files[i]] = reason;
            }
        }

        return new ReadabilityReport(problems, n);
    }
}
