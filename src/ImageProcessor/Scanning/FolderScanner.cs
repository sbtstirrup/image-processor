namespace ImageProcessor.Scanning;

/// <summary>An image file discovered during a folder scan.</summary>
public sealed record ImageFile(string Path, string RelativePath, long Length, DateTime LastWriteTime);

/// <summary>
/// Recursively enumerates image files below a folder on a background thread,
/// reporting them in batches so the UI can stay responsive on large libraries.
/// </summary>
public static class FolderScanner
{
    public static readonly IReadOnlySet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic"
    };

    private const int MaxBatchSize = 200;
    private static readonly TimeSpan MaxBatchDelay = TimeSpan.FromMilliseconds(150);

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

            if (!SupportedExtensions.Contains(info.Extension))
            {
                continue;
            }

            batch.Add(new ImageFile(
                info.FullName,
                System.IO.Path.GetRelativePath(folder, info.FullName),
                info.Length,
                info.LastWriteTime));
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
