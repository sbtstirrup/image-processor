namespace ImageProcessor.Scanning;

public enum MediaKind
{
    Image,
    Video,
}

/// <summary>A media file discovered during a folder scan.</summary>
public sealed record ImageFile(string Path, string RelativePath, long Length, DateTime LastWriteTime, MediaKind Kind = MediaKind.Image)
{
    public bool IsVideo => Kind == MediaKind.Video;
}

/// <summary>
/// Recursively enumerates image and video files below a folder on a background
/// thread, reporting them in batches so the UI can stay responsive on large libraries.
/// </summary>
public static class FolderScanner
{
    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif", ".nef"
    };

    /// <summary>Containers Windows Media Foundation can open on Windows 10 and later.</summary>
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".mkv"
    };

    private const int MaxBatchSize = 200;
    private static readonly TimeSpan MaxBatchDelay = TimeSpan.FromMilliseconds(150);

    public static MediaKind? KindOf(string path)
    {
        var extension = System.IO.Path.GetExtension(path);
        if (ImageExtensions.Contains(extension)) return MediaKind.Image;
        if (VideoExtensions.Contains(extension)) return MediaKind.Video;
        return null;
    }

    /// <summary>
    /// Scans <paramref name="folder"/> and reports batches of files to
    /// <paramref name="progress"/>. Returns the total number of files found.
    /// Inaccessible subfolders are skipped silently.
    /// </summary>
    public static Task<int> ScanAsync(string folder, IProgress<IReadOnlyList<ImageFile>> progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => Scan(folder, progress, cancellationToken), cancellationToken);
    }

    private static int Scan(string folder, IProgress<IReadOnlyList<ImageFile>> progress, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
        };

        var batch = new List<ImageFile>(MaxBatchSize);
        var batchStarted = DateTime.UtcNow;
        int total = 0;

        foreach (var info in new DirectoryInfo(folder).EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (KindOf(info.FullName) is not { } kind)
            {
                continue;
            }

            batch.Add(new ImageFile(
                info.FullName,
                System.IO.Path.GetRelativePath(folder, info.FullName),
                info.Length,
                info.LastWriteTime,
                kind));
            total++;

            if (batch.Count >= MaxBatchSize || DateTime.UtcNow - batchStarted >= MaxBatchDelay)
            {
                progress.Report(batch);
                batch = new List<ImageFile>(MaxBatchSize);
                batchStarted = DateTime.UtcNow;
            }
        }

        if (batch.Count > 0)
        {
            progress.Report(batch);
        }

        return total;
    }
}
