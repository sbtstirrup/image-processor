using System.Text.RegularExpressions;
using ImageProcessor.Scanning;
using Windows.Storage;

namespace ImageProcessor.Analysis;

/// <summary>
/// A short clip that belongs to a still photo (an iPhone Live Photo, or the
/// equivalent motion photo from other phones). <see cref="Photo"/> is null when
/// the still is no longer present next to the clip.
/// </summary>
public sealed record LivePhotoClip(ImageFile? Photo, TimeSpan Duration)
{
    public bool PhotoPresent => Photo is not null;

    public string Describe() => PhotoPresent
        ? $"Live Photo clip of {Photo!.RelativePath}"
        : "Live Photo clip (photo no longer present)";
}

public sealed record LivePhotoReport(IReadOnlyDictionary<ImageFile, LivePhotoClip> Clips, int VideosAnalysed, int VideosUnreadable)
{
    public bool IsClip(ImageFile file) => Clips.ContainsKey(file);

    public IEnumerable<ImageFile> ClipsWithPhoto => Clips.Where(kv => kv.Value.PhotoPresent).Select(kv => kv.Key);

    /// <summary>
    /// Returns the report with <paramref name="file"/> removed. Removing a clip drops it;
    /// removing a photo marks its clip as orphaned.
    /// </summary>
    public LivePhotoReport Without(ImageFile file)
    {
        var clips = new Dictionary<ImageFile, LivePhotoClip>(Clips);
        bool wasClip = clips.Remove(file);

        foreach (var (clip, match) in Clips)
        {
            if (match.Photo == file)
            {
                clips[clip] = match with { Photo = null };
            }
        }

        return new LivePhotoReport(clips, wasClip || file.IsVideo ? Math.Max(0, VideosAnalysed - 1) : VideosAnalysed, VideosUnreadable);
    }
}

/// <summary>
/// Finds Live Photo companion clips. A video counts when it is short and sits next
/// to a still image with the same base name. A short camera-named clip with no still
/// is reported as an orphaned clip when either the folder is a Google Takeout export
/// (recognisable by its JSON sidecars) and the clip has no sidecar of its own, or most
/// short camera-named clips in that folder are paired, so the unpaired ones almost
/// certainly lost their still.
/// </summary>
public sealed class LivePhotoDetector
{
    /// <summary>Live Photos are about 3 s; allow a little slack for other phones' motion photos.</summary>
    public static readonly TimeSpan MaxClipDuration = TimeSpan.FromSeconds(5);

    private static readonly Regex CameraName = new(@"^(IMG|MVI|DSC|PXL|VID)[_-]?\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    public Task<LivePhotoReport> AnalyseAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => AnalyseCoreAsync(files, progress, cancellationToken), cancellationToken);
    }

    private async Task<LivePhotoReport> AnalyseCoreAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        var videos = files.Where(f => f.IsVideo).ToArray();
        var photosByKey = files.Where(f => !f.IsVideo)
            .GroupBy(f => Key(f.Path))
            .ToDictionary(g => g.Key, g => g.First());

        // Sidecar JSON files per directory (Google Takeout writes "<file>.supplemental-metadata.json" and truncated variants).
        var sidecarsByDirectory = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in videos.Select(v => Path.GetDirectoryName(v.Path)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var json in Directory.EnumerateFiles(directory, "*.json"))
                {
                    set.Add(Path.GetFileName(json));
                }
            }
            catch (Exception)
            {
                // Unreadable directory: treat as having no sidecars.
            }
            sidecarsByDirectory[directory] = set;
        }

        var durations = new TimeSpan?[videos.Length];
        int completed = 0;
        await Parallel.ForAsync(0, videos.Length, new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken }, async (i, token) =>
        {
            durations[i] = await ReadDurationAsync(videos[i].Path);
            progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), videos.Length));
        });

        cancellationToken.ThrowIfCancellationRequested();

        // First pass: pair short clips with a same-name still, and count short camera-named clips per folder.
        var clips = new Dictionary<ImageFile, LivePhotoClip>();
        var candidates = new List<(ImageFile Video, TimeSpan Duration)>();
        var shortCameraClipsByDirectory = new Dictionary<string, (int Total, int Paired)>(StringComparer.OrdinalIgnoreCase);
        int unreadable = 0;
        for (int i = 0; i < videos.Length; i++)
        {
            var video = videos[i];
            if (durations[i] is not { } duration)
            {
                unreadable++;
                continue;
            }
            if (duration > MaxClipDuration)
            {
                continue;
            }

            photosByKey.TryGetValue(Key(video.Path), out var photo);
            bool cameraNamed = CameraName.IsMatch(Path.GetFileNameWithoutExtension(video.Path));
            var directory = Path.GetDirectoryName(video.Path)!;
            if (cameraNamed)
            {
                var counts = shortCameraClipsByDirectory.GetValueOrDefault(directory);
                shortCameraClipsByDirectory[directory] = (counts.Total + 1, counts.Paired + (photo is not null ? 1 : 0));
            }

            if (photo is not null)
            {
                clips[video] = new LivePhotoClip(photo, duration);
            }
            else if (cameraNamed)
            {
                candidates.Add((video, duration));
            }
        }

        // Second pass: orphan clips. Either the folder is a Takeout export and the clip has no sidecar
        // of its own, or most short camera-named clips in the folder are paired Live Photos, which
        // makes the unpaired ones very likely clips whose still has since been removed.
        foreach (var (video, duration) in candidates)
        {
            var directory = Path.GetDirectoryName(video.Path)!;
            var sidecars = sidecarsByDirectory[directory];
            bool takeoutOrphan = sidecars.Count > 0 && !HasOwnSidecar(sidecars, Path.GetFileName(video.Path));

            var (total, paired) = shortCameraClipsByDirectory[directory];
            bool mostlyLivePhotos = paired >= MinPairedForMajorityRule && paired * 2 >= total;

            if (takeoutOrphan || mostlyLivePhotos)
            {
                clips[video] = new LivePhotoClip(null, duration);
            }
        }

        return new LivePhotoReport(clips, videos.Length, unreadable);
    }

    /// <summary>Paired clips needed in a folder before unpaired short clips there are assumed to be orphans.</summary>
    public const int MinPairedForMajorityRule = 3;

    private static string Key(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path)).ToUpperInvariant();

    private static bool HasOwnSidecar(HashSet<string> sidecars, string fileName) =>
        sidecars.Any(s => s.StartsWith(fileName + ".", StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads the duration from the container metadata without decoding any frames.</summary>
    public static async Task<TimeSpan?> ReadDurationAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var properties = await file.Properties.GetVideoPropertiesAsync();
            // Files Media Foundation cannot parse come back with a zero duration rather than an error.
            return properties.Duration > TimeSpan.Zero ? properties.Duration : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
