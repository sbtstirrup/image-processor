using ImageProcessor.Organising;
using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

/// <summary>
/// Photos of the same scene taken moments apart: a burst, or several tries at one
/// shot. <see cref="Files"/> is ordered sharpest first. These are not copies, so
/// nothing is removed automatically; the group is there to be reviewed.
/// </summary>
public sealed record SimilarShotGroup(int Id, IReadOnlyList<ImageFile> Files, TimeSpan Span)
{
    public ImageFile Sharpest => Files[0];
}

/// <summary>
/// How one file sits in its group. <see cref="Offset"/> is its capture time relative
/// to the sharpest shot; <see cref="Distance"/> is its hash distance from it.
/// </summary>
public sealed record SimilarShotMatch(SimilarShotGroup Group, bool IsSharpest, double Sharpness, TimeSpan Offset, int Distance)
{
    public string Describe()
    {
        if (IsSharpest) return "Sharpest of similar shots";
        double seconds = Offset.TotalSeconds;
        string when = seconds == 0 ? "same moment" : $"{(seconds > 0 ? "+" : "-")}{Math.Abs(seconds):0.#} s";
        return $"Similar shot ({when})";
    }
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
            var sharpestOffset = matches[remaining[0]].Offset;
            var newGroup = new SimilarShotGroup(group.Id, remaining, group.Span);
            groups.Add(newGroup);
            for (int i = 0; i < remaining.Count; i++)
            {
                var old = matches[remaining[i]];
                matches[remaining[i]] = old with { Group = newGroup, IsSharpest = i == 0, Offset = old.Offset - sharpestOffset };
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
/// Files that are duplicate copies of another are left out, so a group never repeats
/// what the duplicate check already found.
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
                    signatures[i] = ImageSignature.Compute(file.Path, cancellationToken);
                    taken[i] = CaptureDate.GetFromMetadata(file);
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
        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        var distances = new Dictionary<(int, int), int>();

        for (int a = 0; a < order.Length; a++)
        {
            int i = order[a];
            for (int b = a + 1; b < order.Length; b++)
            {
                int j = order[b];
                if (taken[j]!.Value - taken[i]!.Value > TimeWindow) break;
                var match = signatures[i]!.CompareUpright(signatures[j]!);
                if (match.Distance <= DistanceThreshold)
                {
                    Union(parent, i, j);
                    distances[(Math.Min(i, j), Math.Max(i, j))] = match.Distance;
                }
            }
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
                using var bitmap = Imaging.ImageDecoder.Decode(candidates[i].Path, ImageQuality.DecodeSize, cancellationToken);
                sharpness[i] = bitmap is null ? 0 : ImageQuality.LaplacianVariance(bitmap);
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

        var groups = new List<SimilarShotGroup>();
        var matches = new Dictionary<ImageFile, SimilarShotMatch>();
        int id = 0;
        foreach (var cluster in clusters.OrderBy(m => m.Min(i => taken[i])))
        {
            var ranked = cluster.OrderByDescending(i => sharpness[i]).ThenBy(i => taken[i]).ToList();
            int sharpest = ranked[0];
            var span = cluster.Max(i => taken[i]!.Value) - cluster.Min(i => taken[i]!.Value);
            var group = new SimilarShotGroup(++id, ranked.Select(i => candidates[i]).ToList(), span);
            groups.Add(group);
            foreach (int i in ranked)
            {
                int distance = i == sharpest ? 0
                    : distances.TryGetValue((Math.Min(i, sharpest), Math.Max(i, sharpest)), out var d) ? d
                    : signatures[i]!.CompareUpright(signatures[sharpest]!).Distance;
                matches[candidates[i]] = new SimilarShotMatch(group, i == sharpest, sharpness[i], taken[i]!.Value - taken[sharpest]!.Value, distance);
            }
        }

        int undated = Enumerable.Range(0, n).Count(i => signatures[i] is not null && taken[i] is null);
        return new SimilarShotReport(groups, matches, n, undated);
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
