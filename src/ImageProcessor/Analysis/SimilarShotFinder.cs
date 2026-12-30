using System.Collections.Concurrent;
using ImageProcessor.Organising;
using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

/// <summary>
/// Photos of the same scene taken moments apart: a burst, or several tries at one
/// shot. <see cref="Files"/> is ordered sharpest first. These are not copies, so
/// the group is there to be reviewed, unless it is <see cref="Matching"/>: every other
/// shot in it shows the same thing as the sharpest (see <see cref="ShotComparer"/>), so the
/// sharpest can be kept and the rest let go unseen.
/// <see cref="Span"/> is the time from the first shot to the last, or null for a
/// group of pictures that record no capture time.
/// </summary>
public sealed record SimilarShotGroup(int Id, IReadOnlyList<ImageFile> Files, TimeSpan? Span, bool Matching = false)
{
    public ImageFile Sharpest => Files[0];

    public string DescribeSpan() => Span is { } span ? $"taken within {SimilarShotMatch.Duration(span)}" : "with no capture time";

    /// <summary>The shots that give way to the sharpest.</summary>
    public IEnumerable<ImageFile> Others => Files.Skip(1);
}

/// <summary>
/// How one file sits in its group. <see cref="Offset"/> is its capture time relative
/// to the sharpest shot, null when the pictures record none; <see cref="Distance"/>
/// is its hash distance from it.
/// </summary>
public sealed record SimilarShotMatch(SimilarShotGroup Group, bool IsSharpest, double Sharpness, TimeSpan? Offset, int Distance, ShotVerdict? Look = null)
{
    public string Describe()
    {
        if (IsSharpest) return "Sharpest of similar shots";
        string kind = Look?.Same == true ? "Same shot" : "Similar shot";
        if (Offset is not { } offset) return kind;
        string when = offset == TimeSpan.Zero ? "same moment" : $"{(offset > TimeSpan.Zero ? "+" : "-")}{Duration(offset.Duration())}";
        return $"{kind} ({when})";
    }

    /// <summary>A length of time as "12.5 s" or "4 min 5 s".</summary>
    public static string Duration(TimeSpan span) =>
        span.TotalSeconds < 60 ? $"{span.TotalSeconds:0.#} s" : $"{(int)span.TotalMinutes} min {span.Seconds} s";
}

public sealed record SimilarShotReport(
    IReadOnlyList<SimilarShotGroup> Groups,
    IReadOnlyDictionary<ImageFile, SimilarShotMatch> Matches,
    int FilesAnalysed,
    int FilesUndated)
{
    public bool IsInGroup(ImageFile file) => Matches.ContainsKey(file);

    /// <summary>Every member that is not the sharpest of its group.</summary>
    public IEnumerable<ImageFile> Alternates => Matches.Where(kv => !kv.Value.IsSharpest).Select(kv => kv.Key);

    /// <summary>Returns the report with <paramref name="file"/> removed; a group left with one member is dissolved.</summary>
    public SimilarShotReport Without(ImageFile file)
    {
        if (!Matches.TryGetValue(file, out var removed))
        {
            return this with { FilesAnalysed = Math.Max(0, FilesAnalysed - 1) };
        }

        var groups = new List<SimilarShotGroup>(Groups.Count);
        var matches = new Dictionary<ImageFile, SimilarShotMatch>(Matches);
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

            // Members are already in sharpness order, so the first survivor is the new sharpest.
            // The closer look was at each shot against the sharpest. If that is the one that
            // went, the rest were never compared with each other, and nothing is known.
            bool sharpestGone = group.Sharpest == file;
            var sharpestOffset = matches[remaining[0]].Offset;
            bool matching = !sharpestGone && remaining.Skip(1).All(f => matches[f].Look?.Same == true);
            var newGroup = new SimilarShotGroup(group.Id, remaining, group.Span, matching);
            groups.Add(newGroup);
            for (int i = 0; i < remaining.Count; i++)
            {
                var old = matches[remaining[i]];
                matches[remaining[i]] = old with
                {
                    Group = newGroup,
                    IsSharpest = i == 0,
                    Offset = old.Offset - sharpestOffset,
                    Look = sharpestGone || i == 0 ? null : old.Look,
                };
            }
        }

        return new SimilarShotReport(groups, matches, Math.Max(0, FilesAnalysed - 1), FilesUndated);
    }
}

/// <summary>
/// Groups images that were taken within <see cref="TimeWindow"/> of each other and
/// whose perceptual hashes are within <see cref="DistanceThreshold"/> bits (upright
/// only: a burst is never mirrored). Both signals are required: the hash alone would
/// pair unrelated flat images, and time alone would pair every photo of an outing.
/// <para>
/// Time is only evidence when the camera set it. Where more than <see cref="CrowdLimit"/>
/// pictures claim the same half minute the times were stamped in bulk by a recovery or
/// export tool, and pictures with no capture time have none to compare. In both cases the
/// pair must also show the same recognisable spots in the same arrangement (the ones the
/// cropped-copy check uses, <see cref="CropFeatures"/>), and undated pictures are only
/// compared with others in their folder.
/// </para>
/// Files that are duplicate copies of another are left out, so a group never repeats
/// what the duplicate check already found.
/// <para>
/// Each shot in a group is then compared with the sharpest more closely (see
/// <see cref="ShotComparer"/>), which settles whether it shows anything the sharpest does not.
/// </para>
/// </summary>
public sealed class SimilarShotFinder
{
    /// <summary>Maximum gap between two shots for them to be linked. Calibrated on phone bursts and retakes.</summary>
    public TimeSpan TimeWindow { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Maximum dHash and pHash distance for two shots to be linked. Looser than the
    /// duplicate threshold: the subject moves between tries. Beyond about 24 bits the
    /// pairs are mostly different poses or framings of the same outing.
    /// </summary>
    public int DistanceThreshold { get; init; } = 20;

    /// <summary>
    /// A picture with more than this many others inside <see cref="TimeWindow"/> has a capture
    /// time that cannot be the camera's. The longest real burst in the test library put 60
    /// others in the window; a folder of recovered files put over 600.
    /// </summary>
    public int CrowdLimit { get; init; } = 100;

    /// <summary>
    /// Spots two pictures must share, in the same arrangement, where the capture time cannot
    /// vouch for them. With fewer than this, about one sampled pair in five was a different view.
    /// </summary>
    public int MinSpots { get; init; } = 10;

    public CropFeatureStore Store { get; init; } = CropFeatureStore.Shared;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// Finds similar shots among <paramref name="files"/>. Signatures and capture times
    /// already computed by the duplicate check are reused when <paramref name="duplicates"/>
    /// is given; the rest are computed here.
    /// </summary>
    public Task<SimilarShotReport> FindAsync(IReadOnlyList<ImageFile> files, DuplicateReport? duplicates, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => Find(files, duplicates, progress, cancellationToken), cancellationToken);
    }

    private SimilarShotReport Find(IReadOnlyList<ImageFile> files, DuplicateReport? duplicates, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        // Only one file per duplicate group takes part: its best copy.
        var candidates = files
            .Where(f => !f.IsVideo && (duplicates is null || !duplicates.Matches.TryGetValue(f, out var m) || m.IsBest))
            .ToList();
        int n = candidates.Count;
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken };

        int total = n;
        int completed = 0;
        void Step() => progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), total));

        // Phase 1: signature and capture time for every candidate.
        var signatures = new ImageSignature?[n];
        var taken = new DateTime?[n];
        Parallel.For(0, n, options, i =>
        {
            var file = candidates[i];
            try
            {
                if (duplicates?.Signatures.TryGetValue(file, out var cached) == true)
                {
                    signatures[i] = cached;
                    taken[i] = duplicates.CaptureTimes.TryGetValue(file, out var t) ? t : null;
                }
                else
                {
                    signatures[i] = ImageSignature.Compute(file, cancellationToken);
                    taken[i] = CaptureDate.GetFromMetadataCached(file);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                signatures[i] = null;
            }
            Step();
        });

        cancellationToken.ThrowIfCancellationRequested();

        // Phase 2: link pairs close in both time and appearance. Sorting by time keeps the
        // inner loop short: it stops as soon as the gap exceeds the window.
        var order = Enumerable.Range(0, n).Where(i => taken[i] is not null && signatures[i] is not null).OrderBy(i => taken[i]).ToArray();
        var links = new ConcurrentBag<(int I, int J, int Distance)>();

        // How many other pictures claim to have been taken within the window of each one.
        var crowded = new bool[n];
        for (int a = 0, first = 0, last = 0; a < order.Length; a++)
        {
            var at = taken[order[a]]!.Value;
            while (at - taken[order[first]]!.Value > TimeWindow) first++;
            while (last + 1 < order.Length && taken[order[last + 1]]!.Value - at <= TimeWindow) last++;
            crowded[order[a]] = last - first > CrowdLimit;
        }

        // Pictures with no capture time are compared within their folder only.
        var undatedFolders = Enumerable.Range(0, n).Where(i => taken[i] is null && signatures[i] is not null)
            .GroupBy(i => Path.GetDirectoryName(candidates[i].Path), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.ToArray()).Where(g => g.Length > 1).ToList();

        // The spots are only needed where the capture time cannot vouch for a pair.
        var spots = new CropFeatureSet[n];
        Array.Fill(spots, CropFeatureSet.Empty);
        var needSpots = order.Where(i => crowded[i]).Concat(undatedFolders.SelectMany(g => g)).ToArray();
        Interlocked.Add(ref total, needSpots.Length);
        Parallel.ForEach(needSpots, options, i =>
        {
            try
            {
                spots[i] = Store.GetOrCompute(candidates[i], () => CroppedCopyFinder.ComputeFeatures(candidates[i].Path, cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                spots[i] = CropFeatureSet.Empty;
            }
            Step();
        });

        cancellationToken.ThrowIfCancellationRequested();

        Parallel.For(0, order.Length, options, a =>
        {
            int i = order[a];
            for (int b = a + 1; b < order.Length; b++)
            {
                int j = order[b];
                if (taken[j]!.Value - taken[i]!.Value > TimeWindow) break;
                int distance = signatures[i]!.CompareUpright(signatures[j]!).Distance;
                if (distance > DistanceThreshold) continue;
                if ((crowded[i] || crowded[j]) && SharedSpots(spots[i], spots[j]) < MinSpots) continue;
                links.Add((i, j, distance));
            }
        });

        // Pictures with no capture time: only when hash and spots agree.
        Parallel.ForEach(undatedFolders, options, folder =>
        {
            for (int a = 0; a < folder.Length; a++)
            {
                for (int b = a + 1; b < folder.Length; b++)
                {
                    int i = folder[a], j = folder[b];
                    int distance = signatures[i]!.CompareUpright(signatures[j]!).Distance;
                    if (distance <= DistanceThreshold && SharedSpots(spots[i], spots[j]) >= MinSpots)
                    {
                        links.Add((i, j, distance));
                    }
                }
            }
        });

        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        var distances = new Dictionary<(int, int), int>();
        foreach (var (i, j, distance) in links)
        {
            Union(parent, i, j);
            distances[(Math.Min(i, j), Math.Max(i, j))] = distance;
        }

        var members = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(parent, i);
            if (!members.TryGetValue(root, out var list)) members[root] = list = [];
            list.Add(i);
        }
        var clusters = members.Values.Where(m => m.Count > 1).ToList();

        // Phase 3: sharpness of every grouped file, to pick the one worth keeping.
        var grouped = clusters.SelectMany(m => m).ToArray();
        Interlocked.Add(ref total, grouped.Length);
        var sharpness = new double[n];
        Parallel.ForEach(grouped, options, i =>
        {
            try
            {
                sharpness[i] = ImageQuality.MeasureSharpness(candidates[i], cancellationToken) ?? 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                sharpness[i] = 0;
            }
            Step();
        });

        cancellationToken.ThrowIfCancellationRequested();

        // Dated groups in time order, then the undated ones in file order; each sharpest first.
        var ordered = clusters.OrderBy(m => m.Min(i => taken[i]) ?? DateTime.MaxValue).ThenBy(m => m.Min())
            .Select(m => m.OrderByDescending(i => sharpness[i]).ThenBy(i => taken[i]).ToList())
            .ToList();

        // Phase 4: look closer at each shot against the sharpest of its group. The hashes say
        // the pictures are alike as a whole; this says whether anything in them differs.
        var looks = new ShotVerdict?[n];
        Interlocked.Add(ref total, ordered.Sum(m => m.Count - 1));
        Parallel.ForEach(ordered, options, ranked =>
        {
            var best = candidates[ranked[0]];
            ShotReference? reference = null;
            try
            {
                foreach (int i in ranked.Skip(1))
                {
                    // Remembered with the file, for as long as it is compared with the same sharpest shot.
                    // An answer of "not compared" may be a passing failure, and is asked for again.
                    looks[i] = AnalysisCache.Shared.GetOrCompute(candidates[i], AnalysisCache.ShotLook,
                        stored => stored.Against == best.Path && stored.Length == best.Length && stored.Ticks == best.LastWriteTime.Ticks,
                        () => new StoredLook(best.Path, best.Length, best.LastWriteTime.Ticks, (reference ??= new ShotReference(best.Path, cancellationToken)).Judge(candidates[i].Path)),
                        stored => stored.Verdict.Gap != ShotGap.NotCompared).Verdict;
                    Step();
                }
            }
            finally
            {
                reference?.Dispose();
            }
        });

        cancellationToken.ThrowIfCancellationRequested();

        var groups = new List<SimilarShotGroup>();
        var matches = new Dictionary<ImageFile, SimilarShotMatch>();
        int id = 0;
        foreach (var ranked in ordered)
        {
            int sharpest = ranked[0];
            TimeSpan? span = ranked.Max(i => taken[i]) - ranked.Min(i => taken[i]);
            var group = new SimilarShotGroup(++id, ranked.Select(i => candidates[i]).ToList(), span, ranked.Skip(1).All(i => looks[i]?.Same == true));
            groups.Add(group);
            foreach (int i in ranked)
            {
                int distance = i == sharpest ? 0
                    : distances.TryGetValue((Math.Min(i, sharpest), Math.Max(i, sharpest)), out var d) ? d
                    : signatures[i]!.CompareUpright(signatures[sharpest]!).Distance;
                matches[candidates[i]] = new SimilarShotMatch(group, i == sharpest, sharpness[i], taken[i] - taken[sharpest], distance, i == sharpest ? null : looks[i]);
            }
        }

        int undated = Enumerable.Range(0, n).Count(i => signatures[i] is not null && taken[i] is null);
        return new SimilarShotReport(groups, matches, n, undated);
    }

    /// <summary>What the closer look at a shot found, and the sharpest shot it was compared with, as it was then.</summary>
    internal sealed record StoredLook(string Against, long Length, long Ticks, ShotVerdict Verdict);

    /// <summary>How many spots the two pictures show in the same arrangement.</summary>
    private static int SharedSpots(CropFeatureSet a, CropFeatureSet b) =>
        a.Features.Length == 0 || b.Features.Length == 0 ? 0 : CropMatcher.EstimateEitherWay(a.Features, b.Features)?.Inliers ?? 0;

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
