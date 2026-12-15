using System.Text.RegularExpressions;
using ImageProcessor.Scanning;
using Windows.Storage;

namespace ImageProcessor.Analysis;

/// <summary>
/// A short clip that belongs to a still photo (an iPhone Live Photo, or the
/// equivalent motion photo from other phones). <see cref="Photo"/> is null when
/// the still is no longer present next to the clip. <see cref="HasLivePhotoMarker"/> says
/// the file carries the metadata Apple writes into a Live Photo's clip and into nothing else.
/// <see cref="MatchedByIdentifier"/> says the photo was found by the content identifier the
/// two files share, not merely by having the same name.
/// </summary>
public sealed record LivePhotoClip(ImageFile? Photo, TimeSpan Duration, bool HasLivePhotoMarker, bool MatchedByIdentifier = false)
{
    public bool PhotoPresent => Photo is not null;

    /// <summary>No photo, but the file's own metadata says it was recorded as half of a Live Photo.</summary>
    public bool IsConfirmedOrphan => !PhotoPresent && HasLivePhotoMarker;

    /// <summary>
    /// No photo and no Live Photo metadata: flagged only because of its length, name and
    /// folder, so it may be an ordinary short video.
    /// </summary>
    public bool MayBeVideo => !PhotoPresent && !HasLivePhotoMarker;

    public string Describe() => PhotoPresent
        ? $"Live Photo clip of {Photo!.RelativePath}{(MatchedByIdentifier ? " (matched by identifier)" : "")}"
        : HasLivePhotoMarker
            ? "Live Photo clip (photo no longer present)"
            : "Short clip with no photo (may be an ordinary video)";
}

public sealed record LivePhotoReport(IReadOnlyDictionary<ImageFile, LivePhotoClip> Clips, int VideosAnalysed, int VideosUnreadable)
{
    public bool IsClip(ImageFile file) => Clips.ContainsKey(file);

    public IEnumerable<ImageFile> ClipsWithPhoto => Clips.Where(kv => kv.Value.PhotoPresent).Select(kv => kv.Key);

    /// <summary>Clips paired with a photo of a different name or folder, which only the identifier could find.</summary>
    public int FoundByIdentifierAlone => Clips.Count(kv => kv.Value.MatchedByIdentifier && !LivePhotoDetector.SameName(kv.Key, kv.Value.Photo!));

    /// <summary>Clips with no photo, whether confirmed as Live Photo clips or not.</summary>
    public IEnumerable<ImageFile> Orphans => Clips.Where(kv => !kv.Value.PhotoPresent).Select(kv => kv.Key);

    public IEnumerable<ImageFile> ConfirmedOrphans => Clips.Where(kv => kv.Value.IsConfirmedOrphan).Select(kv => kv.Key);

    public IEnumerable<ImageFile> PossibleVideos => Clips.Where(kv => kv.Value.MayBeVideo).Select(kv => kv.Key);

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
                clips[clip] = match with { Photo = null, MatchedByIdentifier = false };
            }
        }

        return new LivePhotoReport(clips, wasClip || file.IsVideo ? Math.Max(0, VideosAnalysed - 1) : VideosAnalysed, VideosUnreadable);
    }
}

/// <summary>
/// Finds Live Photo companion clips. A video counts when it is short and either shares
/// Apple's content identifier with a still anywhere in the folder tree, or sits next
/// to a still image with the same base name. A short clip with no still is an orphan
/// in one of two ways. If it carries Apple's Live Photo metadata it is certainly a Live
/// Photo clip, whatever it is called and wherever it sits. Otherwise a camera-named clip
/// is still reported, but as one that may be an ordinary video, when either the folder is
/// a Google Takeout export (recognisable by its JSON sidecars) and the clip has no sidecar
/// of its own, or most short camera-named clips in that folder are paired.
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
        var metadata = new LivePhotoClipMetadata?[videos.Length];
        int completed = 0;
        int total = videos.Length;
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken };
        await Parallel.ForAsync(0, videos.Length, options, async (i, token) =>
        {
            durations[i] = await AnalysisCache.Shared.GetOrComputeAsync(videos[i], AnalysisCache.VideoDuration, () => ReadDurationAsync(videos[i].Path));
            if (durations[i] is { } duration && duration <= MaxClipDuration)
            {
                metadata[i] = AnalysisCache.Shared.GetOrCompute(videos[i], AnalysisCache.LivePhotoClip, () => LivePhotoIdentifier.ReadClip(videos[i].Path));
            }
            progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), total));
        });

        cancellationToken.ThrowIfCancellationRequested();

        // Photos by content identifier, read only when some clip has one to look up. A shot kept
        // as both HEIC and JPEG, or copied, gives several photos the same identifier.
        var photosByIdentifier = new Dictionary<string, List<ImageFile>>(StringComparer.Ordinal);
        if (metadata.Any(m => m?.ContentIdentifier is not null))
        {
            var stills = files.Where(f => !f.IsVideo && IdentifierExtensions.Contains(Path.GetExtension(f.Path))).ToArray();
            var identifiers = new string?[stills.Length];
            total += stills.Length;
            Parallel.For(0, stills.Length, options, i =>
            {
                identifiers[i] = AnalysisCache.Shared.GetOrCompute(stills[i], AnalysisCache.PhotoIdentifier, () => LivePhotoIdentifier.ReadPhoto(stills[i].Path));
                progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), total));
            });
            cancellationToken.ThrowIfCancellationRequested();

            for (int i = 0; i < stills.Length; i++)
            {
                if (identifiers[i] is { } id)
                {
                    if (!photosByIdentifier.TryGetValue(id, out var list))
                    {
                        photosByIdentifier[id] = list = [];
                    }
                    list.Add(stills[i]);
                }
            }
        }
        var identifierByPhoto = photosByIdentifier.SelectMany(kv => kv.Value.Select(p => (Photo: p, Id: kv.Key))).ToDictionary(x => x.Photo, x => x.Id);

        // First pass: pair short clips with their still, and count short camera-named clips per folder.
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

            bool marked = metadata[i]?.HasMarker == true;
            string? identifier = metadata[i]?.ContentIdentifier;
            var directory = Path.GetDirectoryName(video.Path)!;
            photosByKey.TryGetValue(Key(video.Path), out var named);

            // The identifier is the stronger evidence. A photo carrying the clip's identifier is
            // its still whatever the two are called; a same-name photo carrying a different one
            // belongs to another shot, so the name is a coincidence. A same-name photo with no
            // identifier (edited, or re-saved without its metadata) is still taken on its name.
            ImageFile? photo = null;
            bool byIdentifier = false;
            if (identifier is not null && photosByIdentifier.TryGetValue(identifier, out var sameIdentifier))
            {
                photo = sameIdentifier.Contains(named!) ? named
                    : sameIdentifier.FirstOrDefault(p => string.Equals(Path.GetDirectoryName(p.Path), directory, StringComparison.OrdinalIgnoreCase))
                    ?? sameIdentifier[0];
                byIdentifier = true;
            }
            else if (named is not null && (identifier is null || !identifierByPhoto.ContainsKey(named)))
            {
                photo = named;
            }

            bool cameraNamed = CameraName.IsMatch(Path.GetFileNameWithoutExtension(video.Path));
            if (cameraNamed)
            {
                var counts = shortCameraClipsByDirectory.GetValueOrDefault(directory);
                shortCameraClipsByDirectory[directory] = (counts.Total + 1, counts.Paired + (photo is not null ? 1 : 0));
            }

            if (photo is not null)
            {
                clips[video] = new LivePhotoClip(photo, duration, marked, byIdentifier);
            }
            else if (marked)
            {
                // Its own metadata says it is half of a Live Photo: no need to infer anything.
                clips[video] = new LivePhotoClip(null, duration, true);
            }
            else if (cameraNamed)
            {
                candidates.Add((video, duration));
            }
        }

        // Second pass: unpaired clips without the Live Photo metadata, which can only be inferred.
        // Either the folder is a Takeout export and the clip has no sidecar of its own, or most
        // short camera-named clips in the folder are paired Live Photos. Both make a lost still
        // likely, but a short ordinary video fits too, so these are reported as unconfirmed.
        foreach (var (video, duration) in candidates)
        {
            var directory = Path.GetDirectoryName(video.Path)!;
            var sidecars = sidecarsByDirectory[directory];
            bool takeoutOrphan = sidecars.Count > 0 && !HasOwnSidecar(sidecars, Path.GetFileName(video.Path));

            var (inFolder, paired) = shortCameraClipsByDirectory[directory];
            bool mostlyLivePhotos = paired >= MinPairedForMajorityRule && paired * 2 >= inFolder;

            if (takeoutOrphan || mostlyLivePhotos)
            {
                clips[video] = new LivePhotoClip(null, duration, false);
            }
        }

        return new LivePhotoReport(clips, videos.Length, unreadable);
    }

    /// <summary>Paired clips needed in a folder before unpaired short clips there are assumed to be orphans.</summary>
    public const int MinPairedForMajorityRule = 3;

    /// <summary>The still formats that can carry an Apple MakerNote.</summary>
    private static readonly HashSet<string> IdentifierExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".heic", ".heif" };

    /// <summary>True when the two files sit in the same folder under the same base name.</summary>
    public static bool SameName(ImageFile a, ImageFile b) => Key(a.Path) == Key(b.Path);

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
