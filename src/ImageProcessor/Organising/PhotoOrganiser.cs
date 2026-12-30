using ImageProcessor.Analysis;
using ImageProcessor.Scanning;

namespace ImageProcessor.Organising;

/// <summary>
/// Where one file will go, relative to the destination root ("2018\03", or "Undated").
/// <see cref="Inferred"/> is true when the date came from neighbouring camera numbers
/// rather than the file itself.
/// </summary>
public sealed record PlannedMove(ImageFile File, DateTime? Taken, string RelativeFolder, bool Inferred = false);

public sealed record OrganisePlan(IReadOnlyList<PlannedMove> Moves)
{
    public const string UndatedFolder = "Undated";

    public int Undated => Moves.Count(m => m.Taken is null);

    public int Inferred => Moves.Count(m => m.Inferred);

    public long TotalBytes => Moves.Sum(m => m.File.Length);

    /// <summary>Files per year, with undated last.</summary>
    public IEnumerable<(string Year, int Count)> ByYear() =>
        Moves.GroupBy(m => m.Taken?.Year.ToString() ?? UndatedFolder)
            .OrderBy(g => g.Key == UndatedFolder ? 1 : 0).ThenBy(g => g.Key)
            .Select(g => (g.Key, g.Count()));

    public int FolderCount => Moves.Select(m => m.RelativeFolder).Distinct(StringComparer.OrdinalIgnoreCase).Count();
}

public sealed record OrganiseResult(int Moved, long Bytes, int AlreadyInPlace, IReadOnlyList<(ImageFile File, string Error)> Failures, bool Cancelled);

/// <summary>
/// Moves files into Year\Month folders under a destination root. A Live Photo
/// clip takes its photo's date so the pair stays together. Name clashes at the
/// destination get a numeric suffix; a file already at its destination is skipped.
/// </summary>
public static class PhotoOrganiser
{
    public static Task<OrganisePlan> PlanAsync(
        IReadOnlyList<ImageFile> files,
        LivePhotoReport? livePhotos,
        IProgress<AnalysisProgress>? progress,
        CancellationToken cancellationToken) =>
        PlanAsync(files, null, livePhotos, progress, cancellationToken);

    /// <summary>
    /// Plans the move of the files in <paramref name="only"/>, or of every file when it is null.
    /// A file goes where a plan for all of <paramref name="files"/> would put it: a clip still
    /// takes its photo's date and an undated file is still dated by its neighbours in the
    /// camera's numbering, whether or not those are being moved with it. Only the dates that
    /// can bear on the files being moved are read.
    /// </summary>
    public static async Task<OrganisePlan> PlanAsync(
        IReadOnlyList<ImageFile> files,
        IReadOnlyCollection<ImageFile>? only,
        LivePhotoReport? livePhotos,
        IProgress<AnalysisProgress>? progress,
        CancellationToken cancellationToken)
    {
        var dates = new DateTime?[files.Count];
        var read = new bool[files.Count];
        var indexOf = new Dictionary<ImageFile, int>(files.Count);
        for (int i = 0; i < files.Count; i++) indexOf[files[i]] = i;
        int completed = 0, total = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = cancellationToken };

        // The photo a Live Photo clip takes its date from, if it has one in the list.
        int? PhotoOf(int clip) =>
            files[clip].IsVideo && livePhotos?.Clips.TryGetValue(files[clip], out var found) == true
            && found.Photo is { IsVideo: false } photo && indexOf.TryGetValue(photo, out int index)
                ? index
                : null;

        // Reads the dates of the files at these positions that have not been read yet.
        async Task ReadAsync(IEnumerable<int> wanted)
        {
            var batch = wanted.Where(i => !read[i]).ToHashSet();
            foreach (int i in batch.ToList())
            {
                if (PhotoOf(i) is { } photo && !read[photo]) batch.Add(photo);
            }
            int reportTotal = Interlocked.Add(ref total, batch.Count);

            // Photos first, so clips can borrow their photo's date.
            await Parallel.ForEachAsync(batch.Where(i => !files[i].IsVideo), options, async (i, token) =>
            {
                dates[i] = await CaptureDate.GetAsync(files[i]);
                progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), reportTotal));
            });
            await Parallel.ForEachAsync(batch.Where(i => files[i].IsVideo), options, async (i, token) =>
            {
                dates[i] = (PhotoOf(i) is { } photo ? dates[photo] : null) ?? await CaptureDate.GetAsync(files[i]);
                progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), reportTotal));
            });
            foreach (int i in batch) read[i] = true;
        }

        List<int> chosen;
        if (only is null)
        {
            chosen = Enumerable.Range(0, files.Count).ToList();
            await ReadAsync(chosen);
        }
        else
        {
            chosen = only.Where(indexOf.ContainsKey).Select(f => indexOf[f]).Distinct().Order().ToList();
            await ReadAsync(chosen);
            // An undated file is dated by its neighbours in the camera's numbering, so theirs are needed as well.
            var undated = chosen.Where(i => dates[i] is null).ToHashSet();
            if (undated.Count > 0)
            {
                await ReadAsync(Neighbours(files, undated));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        var inferred = InferFromNeighbours(files, dates);

        var moves = new List<PlannedMove>(chosen.Count);
        foreach (int i in chosen)
        {
            var taken = dates[i];
            string folder = taken is { } d ? Path.Combine(d.Year.ToString("0000"), d.Month.ToString("00")) : OrganisePlan.UndatedFolder;
            moves.Add(new PlannedMove(files[i], taken, folder, inferred[i]));
        }
        return new OrganisePlan(moves);
    }

    /// <summary>How far apart two camera numbers may be for one to lend its date to the other.</summary>
    private const int MaxNeighbourDistance = 50;

    private static readonly System.Text.RegularExpressions.Regex CameraNumber =
        new(@"^([A-Za-z]+[_-]?)(\d{3,})$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Phones number every saved image in one sequence, so an undated file such as a
    /// Snapchat save named IMG_3864 sits between dated camera shots IMG_3860 and IMG_3871.
    /// Fills in such gaps from the nearest dated neighbours in the same folder and prefix,
    /// using the nearer neighbour, provided it is within <see cref="MaxNeighbourDistance"/>.
    /// Returns which entries were filled this way.
    /// </summary>
    public static bool[] InferFromNeighbours(IReadOnlyList<ImageFile> files, DateTime?[] dates)
    {
        var inferred = new bool[files.Count];

        foreach (var sequence in Sequences(files))
        {
            var dated = sequence.Where(x => dates[x.Index] is not null)
                .Select(x => (x.Number, Date: dates[x.Index]!.Value))
                .OrderBy(x => x.Number)
                .ToList();
            if (dated.Count == 0)
            {
                continue;
            }
            var numbers = dated.Select(x => x.Number).ToList();

            foreach (var (index, number) in sequence.Where(x => dates[x.Index] is null))
            {
                int pos = numbers.BinarySearch(number);
                if (pos < 0) pos = ~pos;

                (long Number, DateTime Date)? lower = pos > 0 ? dated[pos - 1] : null;
                (long Number, DateTime Date)? upper = pos < dated.Count ? dated[pos] : null;
                long lowerGap = lower is { } l ? number - l.Number : long.MaxValue;
                long upperGap = upper is { } u ? u.Number - number : long.MaxValue;
                var nearest = lowerGap <= upperGap ? lower : upper;
                if (nearest is { } n && Math.Min(lowerGap, upperGap) <= MaxNeighbourDistance)
                {
                    dates[index] = n.Date;
                    inferred[index] = true;
                }
            }
        }

        return inferred;
    }

    /// <summary>
    /// The files with camera-style names, as their positions and numbers, one list for each
    /// folder and prefix: the runs a phone or camera numbered in one sequence.
    /// </summary>
    private static List<List<(int Index, long Number)>> Sequences(IReadOnlyList<ImageFile> files) =>
        Enumerable.Range(0, files.Count)
            .Select(i => (Index: i, Match: CameraNumber.Match(Path.GetFileNameWithoutExtension(files[i].Path))))
            .Where(x => x.Match.Success && long.TryParse(x.Match.Groups[2].Value, out _))
            .GroupBy(x => (Path.GetDirectoryName(files[x.Index].Path) ?? "").ToUpperInvariant() + "|" + x.Match.Groups[1].Value.ToUpperInvariant(),
                x => (x.Index, Number: long.Parse(x.Match.Groups[2].Value)))
            .Select(g => g.ToList())
            .ToList();

    /// <summary>The positions of every file near enough in number to one of <paramref name="undated"/> to lend it a date.</summary>
    private static List<int> Neighbours(IReadOnlyList<ImageFile> files, IReadOnlySet<int> undated)
    {
        var near = new List<int>();
        foreach (var sequence in Sequences(files))
        {
            var wanting = sequence.Where(x => undated.Contains(x.Index)).Select(x => x.Number).Order().ToList();
            if (wanting.Count == 0)
            {
                continue;
            }
            foreach (var (index, number) in sequence)
            {
                int pos = wanting.BinarySearch(number);
                if (pos < 0) pos = ~pos;
                if ((pos < wanting.Count && wanting[pos] - number <= MaxNeighbourDistance)
                    || (pos > 0 && number - wanting[pos - 1] <= MaxNeighbourDistance))
                {
                    near.Add(index);
                }
            }
        }
        return near;
    }

    /// <summary>
    /// Carries out the plan under <paramref name="root"/>. Reports each move as it
    /// happens so the caller can drop the file from its own lists even if a later
    /// move fails or the operation is cancelled.
    /// </summary>
    public static async Task<OrganiseResult> ExecuteAsync(
        OrganisePlan plan,
        string root,
        Action<ImageFile> onMoved,
        IProgress<AnalysisProgress>? progress,
        CancellationToken cancellationToken)
    {
        int moved = 0, inPlace = 0;
        long bytes = 0;
        var failures = new List<(ImageFile, string)>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int done = 0;

        foreach (var move in plan.Moves)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new OrganiseResult(moved, bytes, inPlace, failures, Cancelled: true);
            }

            try
            {
                var folder = Path.Combine(root, move.RelativeFolder);
                var destination = await Task.Run(() =>
                {
                    string fileName = Path.GetFileName(move.File.Path);
                    string natural = Path.Combine(folder, fileName);
                    if (string.Equals(Path.GetFullPath(natural), Path.GetFullPath(move.File.Path), StringComparison.OrdinalIgnoreCase))
                    {
                        taken.Add(natural);
                        return null; // already where it belongs
                    }

                    Directory.CreateDirectory(folder);
                    var target = UniquePath(folder, fileName, taken);
                    File.Move(move.File.Path, target);
                    // A move keeps the contents and times, so what was measured still holds at the new path.
                    Analysis.AnalysisCache.Shared.Rename(move.File.Path, target);
                    MoveSidecars(move.File.Path, target);
                    return target;
                }, CancellationToken.None);

                if (destination is null)
                {
                    inPlace++;
                }
                else
                {
                    moved++;
                    bytes += move.File.Length;
                }
                onMoved(move.File);
            }
            catch (Exception ex)
            {
                failures.Add((move.File, ex.Message));
            }

            progress?.Report(new AnalysisProgress(++done, plan.Moves.Count));
        }

        return new OrganiseResult(moved, bytes, inPlace, failures, Cancelled: false);
    }

    /// <summary>
    /// Takes any Takeout JSON sidecars along with their media file, renamed to match
    /// the file's new name so the capture date survives a later re-organise.
    /// </summary>
    private static void MoveSidecars(string sourcePath, string targetPath)
    {
        foreach (var suffix in CaptureDate.SidecarSuffixes)
        {
            var sidecar = sourcePath + suffix;
            if (!File.Exists(sidecar))
            {
                continue;
            }
            try
            {
                var sidecarTarget = targetPath + suffix;
                if (!File.Exists(sidecarTarget))
                {
                    File.Move(sidecar, sidecarTarget);
                }
            }
            catch (Exception)
            {
                // The media file has moved, which is what matters; a stranded sidecar is harmless.
            }
        }
    }

    /// <summary>
    /// The path to use for <paramref name="fileName"/> in <paramref name="folder"/>, adding
    /// " (2)", " (3)"... while a file already has that name there or another move in this
    /// run has claimed it.
    /// </summary>
    private static string UniquePath(string folder, string fileName, HashSet<string> claimed)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        string candidate = Path.Combine(folder, fileName);
        for (int n = 2; File.Exists(candidate) || !claimed.Add(candidate); n++)
        {
            candidate = Path.Combine(folder, $"{stem} ({n}){extension}");
        }
        return candidate;
    }
}
