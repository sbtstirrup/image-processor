using System.Security.Cryptography;
using ImageProcessor.Organising;
using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

public enum DuplicateKind
{
    /// <summary>Every file in the group is byte-for-byte identical.</summary>
    Exact,
    /// <summary>Files look the same but differ in bytes (re-saved, resized, recompressed, rotated, mirrored).</summary>
    Similar,
}

/// <summary>Why the second file of a two-file group can go without anybody looking.</summary>
public enum PairKind
{
    /// <summary>Not such a pair: more than two files, or the two need a look.</summary>
    None,
    /// <summary>The second is a copy of a picture that was rebuilt or cut short after damage, and the first is that picture undamaged.</summary>
    Repaired,
    /// <summary>Nothing tells the two apart by eye, and the first is at least as large and as well described.</summary>
    LooksSame,
    /// <summary>The same bytes, or the same pixels.</summary>
    Identical,
}

/// <summary>
/// A set of two or more files that duplicate each other. <see cref="Files"/> is
/// ordered best quality first, so <see cref="Best"/> is the one worth keeping.
/// <see cref="Pair"/> says whether this is a pair whose lesser file is safe to remove unseen.
/// </summary>
public sealed record DuplicateGroup(int Id, DuplicateKind Kind, IReadOnlyList<ImageFile> Files, PairKind Pair = PairKind.None)
{
    public ImageFile Best => Files[0];
}

/// <summary>
/// How one file relates to its group. <see cref="IsExact"/> is true when at least
/// one other member is byte-identical to it. <see cref="Quality"/> is null when
/// the file could not be decoded. <see cref="Match"/> is how this file compares
/// with the group's best copy (null for the best copy itself); for a video it is the worst
/// of its compared frames. <see cref="Sameness"/> is what a closer look at the two pictures
/// found: the hashes also pass two frames of a burst, which that look tells apart.
/// </summary>
public sealed record DuplicateMatch(DuplicateGroup Group, bool IsExact, bool IsBest, ImageQuality? Quality, string? ContentHash, SignatureMatch? Match,
    Sameness Sameness = Sameness.Differs)
{
    /// <summary>Issue text for the list: "Exact duplicate", "Similar (mirrored)" and so on.</summary>
    public string Describe()
    {
        if (IsBest) return "Best quality - keep";
        if (IsExact) return "Exact duplicate";
        switch (Sameness)
        {
            case Sameness.Identical: return "Same picture, pixel for pixel";
            case Sameness.LooksSame: return "Looks the same";
            case Sameness.SameData: return "Same camera file, damaged or repaired";
        }
        var transform = Match?.DescribeTransform();
        return string.IsNullOrEmpty(transform) ? "Similar" : $"Similar ({transform})";
    }
}

public sealed record DuplicateReport(
    IReadOnlyList<DuplicateGroup> Groups,
    IReadOnlyDictionary<ImageFile, DuplicateMatch> Matches,
    IReadOnlyDictionary<ImageFile, ImageSignature> Signatures,
    IReadOnlyDictionary<ImageFile, DateTime> CaptureTimes,
    int FilesAnalysed,
    int FilesUndecodable)
{
    /// <summary>
    /// Returns the report with <paramref name="file"/> removed (e.g. after deletion).
    /// Its group is re-ranked; a group left with one member is dissolved.
    /// </summary>
    public DuplicateReport Without(ImageFile file)
    {
        var signatures = new Dictionary<ImageFile, ImageSignature>(Signatures);
        signatures.Remove(file);
        var captureTimes = new Dictionary<ImageFile, DateTime>(CaptureTimes);
        captureTimes.Remove(file);

        if (!Matches.TryGetValue(file, out var removed))
        {
            return this with { Signatures = signatures, CaptureTimes = captureTimes, FilesAnalysed = Math.Max(0, FilesAnalysed - 1) };
        }

        var groups = new List<DuplicateGroup>(Groups.Count);
        var matches = new Dictionary<ImageFile, DuplicateMatch>(Matches);
        matches.Remove(file);

        foreach (var group in Groups)
        {
            if (group != removed.Group)
            {
                groups.Add(group);
                continue;
            }

            var remaining = group.Files.Where(f => f != file).ToList();
            if (remaining.Count < 2)
            {
                foreach (var f in remaining) matches.Remove(f);
                continue;
            }

            var hashes = remaining.Select(f => matches[f].ContentHash).ToList();
            bool allExact = hashes.All(h => h is not null && h == hashes[0]);
            // What was found by looking held against the best copy. If that is the one that
            // went, the rest were never compared with each other: only equal bytes still count.
            bool bestGone = group.Best == file;
            Sameness Seen(ImageFile f) => !bestGone ? matches[f].Sameness
                : matches[f].ContentHash is { } hash && hash == matches[remaining[0]].ContentHash ? Sameness.Identical : Sameness.Differs;
            // Whether the first of the two is undamaged is not looked into again here, so a
            // group cut down to a pair is never called a repaired one.
            var pair = DuplicateFinder.JudgePair(remaining, f => (matches[f].ContentHash, matches[f].Quality, Seen(f)), sound: null);
            var newGroup = new DuplicateGroup(group.Id, allExact ? DuplicateKind.Exact : DuplicateKind.Similar, remaining, pair);
            groups.Add(newGroup);

            var best = remaining[0];
            Signatures.TryGetValue(best, out var bestSignature);
            for (int i = 0; i < remaining.Count; i++)
            {
                var f = remaining[i];
                string? hash = matches[f].ContentHash;
                bool hasTwin = hash is not null && remaining.Any(o => o != f && matches[o].ContentHash == hash);
                SignatureMatch? match = i > 0 && bestSignature is not null && Signatures.TryGetValue(f, out var s) ? bestSignature.CompareTo(s) : null;
                matches[f] = matches[f] with { Group = newGroup, IsExact = hasTwin, IsBest = i == 0, Match = match, Sameness = Seen(f) };
            }
        }

        return new DuplicateReport(groups, matches, signatures, captureTimes, Math.Max(0, FilesAnalysed - 1), FilesUndecodable);
    }
}

public readonly record struct AnalysisProgress(int Completed, int Total);

/// <summary>
/// Finds duplicate files. Exact duplicates (images and videos) are detected by
/// SHA-256 of the file contents, only computed for files that share a length with
/// another file. Near-duplicate videos are detected by length plus the perceptual hashes of
/// a few frames (see <see cref="VideoSignature"/>). Near-duplicate images are detected by perceptual hash: both the
/// dHash and pHash in an <see cref="ImageSignature"/> must agree, under any rotation
/// or mirroring, and the two files must not carry different capture times (two shots
/// of a still scene taken seconds apart hash alike but are not copies). Each group is then ranked by <see cref="ImageQuality"/> to pick the best copy,
/// and every other image in it is compared with that copy more closely (see <see cref="CopyComparer"/>), which settles which pairs are safe to thin out unseen.
/// </summary>
public sealed class DuplicateFinder
{
    /// <summary>Maximum dHash bit distance for two images to count as similar.</summary>
    public int SimilarityThreshold { get; init; } = 8;

    /// <summary>Maximum pHash bit distance; a pair must be within both thresholds.</summary>
    public int FrequencyThreshold { get; init; } = DefaultFrequencyThreshold;

    public const int DefaultFrequencyThreshold = 10;

    /// <summary>
    /// Maximum dHash and pHash distance, on every compared frame, for two videos to count
    /// as the same recording. Looser than for stills: a re-encode shifts which frame falls
    /// at each sampled moment, and compression smears motion.
    /// </summary>
    public int VideoFrameThreshold { get; init; } = 12;

    /// <summary>Videos whose lengths differ by more than this, or by more than <see cref="VideoDurationFraction"/> of the longer one if that is greater, are different recordings.</summary>
    public TimeSpan VideoDurationTolerance { get; init; } = TimeSpan.FromSeconds(0.5);

    public double VideoDurationFraction { get; init; } = 0.02;

    /// <summary>Whether rotated and mirrored copies are matched as well as upright ones.</summary>
    public bool MatchTransformed { get; init; } = true;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    public Task<DuplicateReport> FindAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => Find(files, progress, cancellationToken), cancellationToken);
    }

    private DuplicateReport Find(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        int n = files.Count;
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        };

        // Files that share a length with another are the only candidates for exact matches.
        var contentCandidates = Enumerable.Range(0, n)
            .GroupBy(i => files[i].Length)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToArray();

        // Total grows once we know how many grouped files need quality measurement.
        int total = n + contentCandidates.Length;
        int completed = 0;
        void Step() => progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), total));

        // Phase 1: perceptual signature and capture time for every image; length and a few
        // frame signatures for every video.
        var signatures = new ImageSignature?[n];
        var videoSignatures = new VideoSignature?[n];
        var taken = new DateTime?[n];
        Parallel.For(0, n, options, i =>
        {
            try
            {
                if (files[i].IsVideo)
                {
                    videoSignatures[i] = VideoSignature.Compute(files[i], cancellationToken);
                }
                else
                {
                    signatures[i] = ImageSignature.Compute(files[i], cancellationToken);
                    taken[i] = CaptureDate.GetFromMetadataCached(files[i]);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                signatures[i] = null;
                videoSignatures[i] = null;
            }
            Step();
        });

        // Phase 2: content hash for the candidates.
        var content = new string?[n];
        Parallel.ForEach(contentCandidates, options, i =>
        {
            try
            {
                content[i] = AnalysisCache.Shared.GetOrCompute(files[i], AnalysisCache.ContentHash, () =>
                {
                    using var stream = File.OpenRead(files[i].Path);
                    return Convert.ToHexString(SHA256.HashData(stream));
                });
            }
            catch (Exception)
            {
                content[i] = null;
            }
            Step();
        });

        cancellationToken.ThrowIfCancellationRequested();

        // Phase 3: union files that match exactly or perceptually.
        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;

        foreach (var g in Enumerable.Range(0, n).Where(i => content[i] is not null).GroupBy(i => content[i]))
        {
            int first = -1;
            foreach (int i in g)
            {
                if (first < 0) first = i; else Union(parent, first, i);
            }
        }

        // Every image against every other: the slow part on a large library, so it is shared
        // out over the processors. Which pairs match does not depend on the order they are
        // found in, and they are joined afterwards on this thread.
        var alike = new System.Collections.Concurrent.ConcurrentBag<(int First, int Second)>();
        Parallel.For(0, n, options, i =>
        {
            if (signatures[i] is not { } si) return;
            for (int j = i + 1; j < n; j++)
            {
                if (signatures[j] is { } sj && SameMoment(taken[i], taken[j]) && IsSimilar(si, sj))
                {
                    alike.Add((i, j));
                }
            }
        });
        foreach (var (first, second) in alike)
        {
            Union(parent, first, second);
        }

        // Videos: the same length and the same picture at each sampled moment. Two Live Photo
        // clips of a still scene pass that test, so clips that each carry a Live Photo
        // identifier are only matched when it is the same one.
        var videoIndices = Enumerable.Range(0, n).Where(i => videoSignatures[i] is not null).ToArray();
        var clipIdentifiers = new Dictionary<int, string?>();
        string? ClipIdentifier(int i)
        {
            if (!clipIdentifiers.TryGetValue(i, out var identifier))
            {
                identifier = AnalysisCache.Shared.GetOrCompute(files[i], AnalysisCache.LivePhotoClip, () => LivePhotoIdentifier.ReadClip(files[i].Path)).ContentIdentifier;
                clipIdentifiers[i] = identifier;
            }
            return identifier;
        }
        for (int a = 0; a < videoIndices.Length; a++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int i = videoIndices[a];
            for (int b = a + 1; b < videoIndices.Length; b++)
            {
                int j = videoIndices[b];
                if (CompareVideos(videoSignatures[i]!, videoSignatures[j]!) is { } match && match.IsWithin(VideoFrameThreshold)
                    && !(ClipIdentifier(i) is { } x && ClipIdentifier(j) is { } y && x != y))
                {
                    Union(parent, i, j);
                }
            }
        }

        var members = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(parent, i);
            if (!members.TryGetValue(root, out var list))
            {
                members[root] = list = [];
            }
            list.Add(i);
        }
        var clusters = members.Values.Where(m => m.Count > 1).ToList();

        // Phase 4: measure quality of every grouped file so each group can be ranked.
        var groupedIndices = clusters.SelectMany(m => m).ToArray();
        Interlocked.Add(ref total, groupedIndices.Length);
        var quality = new ImageQuality?[n];
        Parallel.ForEach(groupedIndices, options, i =>
        {
            try
            {
                // A video is ranked on frame size, name and file size; sharpness and camera metadata do not apply.
                quality[i] = files[i].IsVideo
                    ? (videoSignatures[i] is { } v ? new ImageQuality(v.Width, v.Height, 0, files[i].Length, false, ImageQuality.RankName(files[i].Path)) : null)
                    : ImageQuality.Measure(files[i], cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                quality[i] = null;
            }
            Step();
        });

        cancellationToken.ThrowIfCancellationRequested();

        // Phase 5: order each group, best file first.
        var ordered = clusters
            .Select(m => m
                .OrderByDescending(i => quality[i] is not null)
                .ThenByDescending(i => quality[i])
                .ThenBy(i => files[i].Path, StringComparer.OrdinalIgnoreCase)
                .ToList())
            .OrderBy(m => m.Min(i => files[i].Path), StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Phase 6: look closer at each image against the best of its group. The hashes are
        // coarse enough to pass two frames of a burst taken in the same second; this is not.
        var sameness = new Sameness[n];
        var pairs = new PairKind[ordered.Count];
        bool SameBytes(int i, int j) => content[i] is not null && content[i] == content[j];
        Interlocked.Add(ref total, ordered.Sum(m => m.Skip(1).Count(i => !files[i].IsVideo && !SameBytes(i, m[0]))));
        Parallel.For(0, ordered.Count, options, g =>
        {
            var m = ordered[g];
            int best = m[0];
            PictureLook? bestLook = null;
            bool bestRead = false;
            foreach (int i in m.Skip(1))
            {
                if (SameBytes(i, best))
                {
                    sameness[i] = Sameness.Identical;
                    continue;
                }
                if (files[i].IsVideo)
                {
                    continue;
                }
                try
                {
                    if (!files[best].IsVideo)
                    {
                        if (!bestRead)
                        {
                            bestLook = PictureLook.Read(files[best].Path, cancellationToken);
                            bestRead = true;
                        }
                        sameness[i] = CopyComparer.Compare(files[best].Path, bestLook, files[i].Path, PictureLook.Read(files[i].Path, cancellationToken));
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    sameness[i] = Sameness.Differs;
                }
                Step();
            }

            pairs[g] = JudgePair(m.Select(i => files[i]).ToList(), f => { int i = m[f == files[m[0]] ? 0 : 1]; return (content[i], quality[i], sameness[i]); }, IsSound);
        });

        cancellationToken.ThrowIfCancellationRequested();

        // Phase 7: build the groups.
        var groups = new List<DuplicateGroup>();
        var matches = new Dictionary<ImageFile, DuplicateMatch>();

        int id = 0;
        foreach (var m in ordered)
        {
            var pair = pairs[id];
            id++;
            bool allExact = m.All(i => content[i] is not null && content[i] == content[m[0]]);
            var group = new DuplicateGroup(id, allExact ? DuplicateKind.Exact : DuplicateKind.Similar, m.Select(i => files[i]).ToList(), pair);
            groups.Add(group);

            var bestSignature = signatures[m[0]];
            var bestVideo = videoSignatures[m[0]];
            foreach (int i in m)
            {
                bool hasTwin = content[i] is not null && m.Any(j => j != i && content[j] == content[i]);
                SignatureMatch? match = i == m[0] ? null
                    : bestSignature is not null && signatures[i] is { } s ? Compare(bestSignature, s)
                    : bestVideo is not null && videoSignatures[i] is { } vs ? CompareVideos(bestVideo, vs)
                    : null;
                matches[files[i]] = new DuplicateMatch(group, hasTwin, IsBest: i == m[0], quality[i], content[i], match, i == m[0] ? Sameness.Identical : sameness[i]);
            }
        }

        var signatureMap = new Dictionary<ImageFile, ImageSignature>();
        var timeMap = new Dictionary<ImageFile, DateTime>();
        for (int i = 0; i < n; i++)
        {
            if (signatures[i] is { } s) signatureMap[files[i]] = s;
            if (taken[i] is { } t) timeMap[files[i]] = t;
        }

        int undecodable = Enumerable.Range(0, n).Count(i => !files[i].IsVideo && signatures[i] is null);
        return new DuplicateReport(groups, matches, signatureMap, timeMap, n, undecodable);
    }

    /// <summary>
    /// Whether a group is a pair whose second file can go unseen, and why. Files of the same
    /// bytes or pixels always are. A file that only looks the same must not be the larger of
    /// the two, nor the only one carrying the camera's metadata. A file that shares the
    /// other's picture data but shows something else must be named as a repair
    /// (<see cref="ImageQuality.IsRepairName"/>) while the other is not and passes
    /// <paramref name="sound"/>, the thorough damage check: then the other is the picture
    /// the repair approximates.
    /// </summary>
    internal static PairKind JudgePair(IReadOnlyList<ImageFile> files, Func<ImageFile, (string? Hash, ImageQuality? Quality, Sameness Sameness)> facts, Func<ImageFile, bool>? sound)
    {
        if (files.Count != 2)
        {
            return PairKind.None;
        }
        var best = facts(files[0]);
        var other = facts(files[1]);
        if (best.Hash is not null && best.Hash == other.Hash)
        {
            return PairKind.Identical;
        }
        switch (other.Sameness)
        {
            case Sameness.Identical:
                return PairKind.Identical;
            case Sameness.LooksSame:
                return best.Quality is { } kept && other.Quality is { } lesser
                    && kept.PixelCount >= lesser.PixelCount && (kept.HasCameraExif || !lesser.HasCameraExif)
                    ? PairKind.LooksSame : PairKind.None;
            case Sameness.SameData:
                return sound is not null && ImageQuality.IsRepairName(files[1].Path) && !ImageQuality.IsRepairName(files[0].Path)
                    && best.Quality is { } whole && other.Quality is { } repair && whole.PixelCount >= repair.PixelCount && sound(files[0])
                    ? PairKind.Repaired : PairKind.None;
            default:
                return PairKind.None;
        }
    }

    /// <summary>True when the thorough damage check finds nothing wrong with a JPEG.</summary>
    private static bool IsSound(ImageFile file)
    {
        try
        {
            return DamageAnalyser.IsJpegName(file.Path) && DamageAnalyser.Probe(file.Path) is null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private SignatureMatch? CompareVideos(VideoSignature a, VideoSignature b)
    {
        var longer = a.Duration > b.Duration ? a.Duration : b.Duration;
        var tolerance = TimeSpan.FromTicks(Math.Max(VideoDurationTolerance.Ticks, (long)(longer.Ticks * VideoDurationFraction)));
        return a.CompareTo(b, tolerance);
    }

    private SignatureMatch Compare(ImageSignature a, ImageSignature b) => MatchTransformed ? a.CompareTo(b) : a.CompareUpright(b);

    private bool IsSimilar(ImageSignature a, ImageSignature b)
    {
        var match = Compare(a, b);
        return match.DifferenceDistance <= SimilarityThreshold && match.FrequencyDistance <= FrequencyThreshold;
    }

    /// <summary>
    /// True unless both files record a capture time and the times differ. Sub-second
    /// precision is used when both sides have it, so burst shots taken within the same
    /// second are still told apart; otherwise whole seconds are compared.
    /// </summary>
    internal static bool SameMoment(DateTime? a, DateTime? b)
    {
        if (a is not { } x || b is not { } y) return true;
        if (x.Millisecond > 0 && y.Millisecond > 0) return x == y;
        return new DateTime(x.Year, x.Month, x.Day, x.Hour, x.Minute, x.Second) == new DateTime(y.Year, y.Month, y.Day, y.Hour, y.Minute, y.Second);
    }

    private static int Find(int[] parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }
        return i;
    }

    private static void Union(int[] parent, int a, int b)
    {
        a = Find(parent, a);
        b = Find(parent, b);
        if (a != b) parent[b] = a;
    }
}
