using System.Collections.Concurrent;
using System.Drawing;
using ImageProcessor.Imaging;
using ImageProcessor.Organising;
using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

/// <summary>
/// A picture and the crops of it that were found. Neither is a worse copy of the other in
/// the way a duplicate is: the crop may be the framing that was wanted, so the group is
/// there to be reviewed and nothing is removed automatically.
/// </summary>
public sealed record CropGroup(int Id, ImageFile Original, IReadOnlyList<ImageFile> Crops)
{
    public IEnumerable<ImageFile> Files => Crops.Prepend(Original);
}

/// <summary>
/// How one file sits in its group. For a crop, <see cref="AreaKept"/> is the share of the
/// original's area it shows and <see cref="Region"/> where that is, as fractions of the
/// original's width and height; <see cref="Likeness"/> is how closely the two agree there (1 = the same).
/// </summary>
public sealed record CropMatch(CropGroup Group, bool IsOriginal, double AreaKept, RectangleF Region, double Likeness)
{
    public string Describe() => IsOriginal ? "Original of a cropped copy" : $"Cropped copy ({AreaKept:P0} of the original)";
}

public sealed record CroppedCopyReport(
    IReadOnlyList<CropGroup> Groups,
    IReadOnlyDictionary<ImageFile, CropMatch> Matches,
    int FilesAnalysed)
{
    /// <summary>Every member that is a crop of its group's original.</summary>
    public IEnumerable<ImageFile> Crops => Matches.Where(kv => !kv.Value.IsOriginal).Select(kv => kv.Key);

    /// <summary>Returns the report with <paramref name="file"/> removed; a group that loses its original, or its last crop, is dissolved.</summary>
    public CroppedCopyReport Without(ImageFile file)
    {
        if (!Matches.TryGetValue(file, out var removed))
        {
            return this with { FilesAnalysed = Math.Max(0, FilesAnalysed - 1) };
        }

        var groups = new List<CropGroup>(Groups.Count);
        var matches = new Dictionary<ImageFile, CropMatch>(Matches);
        matches.Remove(file);
        foreach (var group in Groups)
        {
            if (group != removed.Group)
            {
                groups.Add(group);
                continue;
            }

            var crops = group.Crops.Where(f => f != file).ToList();
            if (removed.IsOriginal || crops.Count == 0)
            {
                foreach (var f in group.Files)
                {
                    matches.Remove(f);
                }
                continue;
            }

            var newGroup = group with { Crops = crops };
            groups.Add(newGroup);
            foreach (var f in newGroup.Files)
            {
                matches[f] = matches[f] with { Group = newGroup };
            }
        }
        return new CroppedCopyReport(groups, matches, Math.Max(0, FilesAnalysed - 1));
    }
}

/// <summary>
/// Finds pictures that are a part of another picture: cropped copies, whether or not they
/// were resized or re-saved afterwards. Hashes of the whole picture, which the duplicate
/// check compares, do not survive a crop, so this works from recognisable spots instead
/// (<see cref="CropFeatures"/>).
/// <para>
/// A pair is reported when enough spots of the smaller view are found in the larger one in
/// the same arrangement (<see cref="CropMatcher"/>), the area that arrangement marks out
/// lies inside the larger picture and is clearly less than all of it, and the two pictures
/// then agree pixel for pixel over that area. Two pictures that both record when they were
/// taken, at different moments, are different shots however alike: a zoomed-in retake is
/// not a crop.
/// </para>
/// </summary>
public sealed class CroppedCopyFinder
{
    /// <summary>Pictures sharing fewer look-alike spots than this are not compared further.</summary>
    public int MinSharedSpots { get; init; } = 3;

    /// <summary>How many spots must agree on where the crop sits.</summary>
    public int MinInliers { get; init; } = 6;

    /// <summary>
    /// How closely the crop and that part of the original must agree (correlation, 1 = the
    /// same) when both record the same capture time, which already says they are one shot.
    /// Crops of real photos, re-saved and resized, score 0.95 and up.
    /// </summary>
    public double MinLikeness { get; init; } = 0.95;

    /// <summary>
    /// The same, when either has no capture time to go by. Stricter, because the next frame
    /// of a burst, or a retake from a step closer, scores up to about 0.96 against the first.
    /// </summary>
    public double MinLikenessUndated { get; init; } = 0.965;

    /// <summary>A "crop" showing more of the original's area than this is a resized copy, which is the duplicate check's business.</summary>
    public double MaxAreaKept { get; init; } = 0.95;

    /// <summary>
    /// Capture times this far apart or more mean two different shots: a crop carries its
    /// original's capture time to the second, or none at all.
    /// </summary>
    public TimeSpan CaptureTolerance { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Spots whose fingerprint piece is shared by more spots than this are too common to say anything.</summary>
    public int MaxBucket { get; init; } = 1500;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    public CropFeatureStore Store { get; init; } = CropFeatureStore.Shared;

    /// <summary>The work picture the spots are found in, or null if the file cannot be decoded.</summary>
    public static GrayImage? LoadWork(string path, CancellationToken cancellationToken = default)
    {
        using var bitmap = ImageDecoder.Decode(path, CropFeatures.WorkSize, cancellationToken);
        return bitmap is null ? null : GrayImage.FromBitmap(bitmap);
    }

    public static CropFeatureSet ComputeFeatures(string path, CancellationToken cancellationToken = default) =>
        LoadWork(path, cancellationToken) is { } work
            ? new CropFeatureSet(work.Width, work.Height, CropFeatures.Extract(work))
            : CropFeatureSet.Empty;

    public Task<CroppedCopyReport> FindAsync(IReadOnlyList<ImageFile> files, DuplicateReport? duplicates, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => Find(files, duplicates, progress, cancellationToken), cancellationToken);
    }

    private CroppedCopyReport Find(IReadOnlyList<ImageFile> files, DuplicateReport? duplicates, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        // One file per duplicate group takes part, its best copy: the others would only repeat it.
        var images = files
            .Where(f => !f.IsVideo && (duplicates is null || !duplicates.Matches.TryGetValue(f, out var m) || m.IsBest))
            .ToList();
        int n = images.Count;
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken };

        int total = n, completed = 0;
        void Step() => progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), total));

        // Phase 1: the spots of every picture.
        var sets = new CropFeatureSet[n];
        Parallel.For(0, n, options, i =>
        {
            try
            {
                sets[i] = Store.GetOrCompute(images[i], () => ComputeFeatures(images[i].Path, cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                sets[i] = CropFeatureSet.Empty;
            }
            Step();
        });
        cancellationToken.ThrowIfCancellationRequested();

        // Phase 2: pairs of pictures with look-alike spots in common.
        var candidates = Candidates(sets, MinSharedSpots, MaxBucket, options);
        total += candidates.Count;

        // Phase 3: where one would sit inside the other, and whether it really is the same picture there.
        var found = new ConcurrentBag<(int Original, int Crop, double AreaKept, RectangleF Region, double Likeness)>();
        var works = new ConcurrentDictionary<int, Lazy<GrayImage?>>();
        GrayImage? Work(int i) => works.GetOrAdd(i, k => new Lazy<GrayImage?>(() => LoadWork(images[k].Path, cancellationToken))).Value;
        var sizes = new ConcurrentDictionary<int, (int Width, int Height)?>();
        (int Width, int Height)? PixelSize(int i) => sizes.GetOrAdd(i, k => ImageDecoder.GetInfo(images[k].Path) is { } info ? (info.Width, info.Height) : null);

        Parallel.ForEach(candidates, options, pair =>
        {
            try
            {
                foreach (var (o, c) in new[] { (pair.A, pair.B), (pair.B, pair.A) })
                {
                    if (Place(sets[o], sets[c]) is not { } placed)
                    {
                        continue;
                    }
                    bool sameMoment = false;
                    if (CaptureDate.GetFromMetadataCached(images[o]) is { } first && CaptureDate.GetFromMetadataCached(images[c]) is { } second)
                    {
                        if ((first - second).Duration() >= CaptureTolerance)
                        {
                            continue;
                        }
                        sameMoment = true;
                    }
                    // A picture cut down and then blown back up to the very same size is not something people make;
                    // two shots from one camera that overlap are.
                    if (PixelSize(o) is not { } originalSize || PixelSize(c) is not { } cropSize || originalSize == cropSize)
                    {
                        continue;
                    }
                    if (Work(o) is not { } originalWork || Work(c) is not { } cropWork)
                    {
                        continue;
                    }
                    double likeness = CropMatcher.Correlation(originalWork, cropWork, placed.Fit);
                    if (likeness >= (sameMoment ? MinLikeness : MinLikenessUndated))
                    {
                        found.Add((o, c, placed.AreaKept, placed.Region, likeness));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // A file that vanished or will not decode now: no match.
            }
            Step();
        });
        cancellationToken.ThrowIfCancellationRequested();

        return BuildReport(images, found.ToList(), n);
    }

    /// <summary>
    /// Where <paramref name="crop"/> sits in <paramref name="original"/>, if enough spots agree
    /// and the place is inside the original and clearly smaller than it.
    /// </summary>
    public (CropFit Fit, double AreaKept, RectangleF Region)? Place(CropFeatureSet original, CropFeatureSet crop)
    {
        if (original.Width == 0 || crop.Width == 0 || CropMatcher.Estimate(original.Features, crop.Features) is not { } fit || fit.Inliers < MinInliers)
        {
            return null;
        }
        double width = crop.Width / fit.Scale, height = crop.Height / fit.Scale;
        const double slack = 2;
        if (fit.Left < -slack || fit.Top < -slack || fit.Left + width > original.Width + slack || fit.Top + height > original.Height + slack)
        {
            return null;
        }
        double area = width * height / ((double)original.Width * original.Height);
        if (area > MaxAreaKept)
        {
            return null;
        }
        var region = new RectangleF(
            (float)Math.Clamp(fit.Left / original.Width, 0, 1), (float)Math.Clamp(fit.Top / original.Height, 0, 1),
            (float)Math.Min(1, width / original.Width), (float)Math.Min(1, height / original.Height));
        return (fit, Math.Min(1, area), region);
    }

    /// <summary>
    /// Pairs of pictures that have at least <paramref name="minShared"/> look-alike spots in
    /// common. Comparing every spot with every other is out of reach for a library, so the
    /// fingerprints are cut into eight 16-bit pieces and only spots with a piece in common
    /// are compared: two fingerprints within <see cref="CropMatcher.SearchDescriptorDistance"/>
    /// bits of each other nearly always have one.
    /// </summary>
    public static List<(int A, int B, int Shared)> Candidates(IReadOnlyList<CropFeatureSet> sets, int minShared, int maxBucket, ParallelOptions options)
    {
        int total = sets.Sum(s => s.Features.Length);
        var all = new CropFeature[total];
        var owner = new int[total];
        for (int i = 0, k = 0; i < sets.Count; i++)
        {
            foreach (var feature in sets[i].Features)
            {
                all[k] = feature;
                owner[k++] = i;
            }
        }

        const int pieces = 8, values = 1 << 16;
        static int Piece(in CropFeature feature, int piece) =>
            (int)(((piece < 4 ? feature.Low : feature.High) >> (piece % 4 * 16)) & 0xFFFF);

        var shared = new Dictionary<long, int>();
        for (int piece = 0; piece < pieces; piece++)
        {
            options.CancellationToken.ThrowIfCancellationRequested();

            // Spots grouped by the value of this piece.
            var start = new int[values + 1];
            for (int k = 0; k < total; k++)
            {
                start[Piece(all[k], piece) + 1]++;
            }
            for (int v = 0; v < values; v++)
            {
                start[v + 1] += start[v];
            }
            var order = new int[total];
            var next = (int[])start.Clone();
            for (int k = 0; k < total; k++)
            {
                order[next[Piece(all[k], piece)]++] = k;
            }

            int current = piece;
            Parallel.For(0, values, options, () => new Dictionary<long, int>(), (v, _, local) =>
            {
                int from = start[v], to = start[v + 1];
                if (to - from < 2 || to - from > maxBucket)
                {
                    return local;
                }
                for (int a = from; a < to; a++)
                {
                    ref readonly var first = ref all[order[a]];
                    int firstOwner = owner[order[a]];
                    for (int b = a + 1; b < to; b++)
                    {
                        int secondOwner = owner[order[b]];
                        ref readonly var second = ref all[order[b]];
                        if (firstOwner == secondOwner || CropFeatures.Distance(first, second) > CropMatcher.SearchDescriptorDistance)
                        {
                            continue;
                        }
                        // A pair that also shares an earlier piece was counted when that piece was done.
                        bool counted = false;
                        for (int p = 0; p < current && !counted; p++)
                        {
                            counted = Piece(first, p) == Piece(second, p);
                        }
                        if (counted)
                        {
                            continue;
                        }
                        long key = firstOwner < secondOwner ? ((long)firstOwner << 32) | (uint)secondOwner : ((long)secondOwner << 32) | (uint)firstOwner;
                        local[key] = local.GetValueOrDefault(key) + 1;
                    }
                }
                return local;
            }, local =>
            {
                lock (shared)
                {
                    foreach (var (key, count) in local)
                    {
                        shared[key] = shared.GetValueOrDefault(key) + count;
                    }
                }
            });
        }

        return shared.Where(kv => kv.Value >= minShared).Select(kv => ((int)(kv.Key >> 32), (int)(kv.Key & 0xFFFFFFFF), kv.Value)).ToList();
    }
    private static CroppedCopyReport BuildReport(List<ImageFile> images, List<(int Original, int Crop, double AreaKept, RectangleF Region, double Likeness)> found, int analysed)
    {
        // Each crop is filed under the widest view it leads back to. Usually that original
        // was matched directly; when only the steps between were (a crop of a crop), the
        // steps are followed and their areas combined.
        var links = found.GroupBy(f => f.Crop).ToDictionary(g => g.Key, g => g.ToList());
        var byOriginal = new SortedDictionary<int, List<(int Crop, double AreaKept, RectangleF Region, double Likeness)>>();
        foreach (var (crop, toOriginals) in links)
        {
            // Of several candidates (the frames of a burst all contain the crop, near enough) the closest match is the one it was cut from.
            var direct = toOriginals.Where(f => !links.ContainsKey(f.Original)).OrderByDescending(f => f.Likeness).ThenBy(f => images[f.Original].Path, StringComparer.OrdinalIgnoreCase).ToList();
            int root;
            double area, likeness;
            RectangleF region;
            if (direct.Count > 0)
            {
                (root, area, region, likeness) = (direct[0].Original, direct[0].AreaKept, direct[0].Region, direct[0].Likeness);
            }
            else
            {
                var step = toOriginals.OrderByDescending(f => f.AreaKept).First();
                (root, area, region, likeness) = (step.Original, step.AreaKept, step.Region, step.Likeness);
                var seen = new HashSet<int> { crop };
                while (links.TryGetValue(root, out var further) && seen.Add(root))
                {
                    var up = further.OrderBy(f => links.ContainsKey(f.Original)).ThenByDescending(f => f.AreaKept).First();
                    region = new RectangleF(up.Region.X + region.X * up.Region.Width, up.Region.Y + region.Y * up.Region.Height, region.Width * up.Region.Width, region.Height * up.Region.Height);
                    area *= up.AreaKept;
                    likeness = Math.Min(likeness, up.Likeness);
                    root = up.Original;
                }
                if (links.ContainsKey(root))
                {
                    continue; // went round in a circle: not a believable family
                }
            }
            if (!byOriginal.TryGetValue(root, out var list))
            {
                byOriginal[root] = list = [];
            }
            list.Add((crop, area, region, likeness));
        }
        var groups = new List<CropGroup>();
        var matches = new Dictionary<ImageFile, CropMatch>();
        foreach (var (root, list) in byOriginal.OrderBy(kv => images[kv.Key].Path, StringComparer.OrdinalIgnoreCase))
        {
            var crops = list.OrderByDescending(c => c.AreaKept).ThenBy(c => images[c.Crop].Path, StringComparer.OrdinalIgnoreCase).ToList();

            var group = new CropGroup(groups.Count + 1, images[root], crops.Select(c => images[c.Crop]).ToList());
            groups.Add(group);
            matches[images[root]] = new CropMatch(group, true, 1, new RectangleF(0, 0, 1, 1), 1);
            foreach (var c in crops)
            {
                matches[images[c.Crop]] = new CropMatch(group, false, c.AreaKept, c.Region, c.Likeness);
            }
        }
        return new CroppedCopyReport(groups, matches, analysed);
    }
}
