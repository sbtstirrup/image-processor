using ImageProcessor.Organising;
using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

public enum DateProblemKind
{
    /// <summary>Nothing says when it was taken; the organiser would put it under "Undated".</summary>
    NoDate,
    /// <summary>Nothing in the file says when it was taken; the organiser would guess from neighbouring camera numbers.</summary>
    Inferred,
    /// <summary>It has a date, but one no camera clock set properly would give.</summary>
    Implausible,
    /// <summary>It sits in a Year\Month folder that is not the month it was taken.</summary>
    Misfiled,
}

/// <summary>What is wrong with one file's capture date. <see cref="Date"/> is the date it has or would be given, if any.</summary>
public sealed record DateProblem(DateProblemKind Kind, DateTime? Date, string Description);

public sealed record DateReport(IReadOnlyDictionary<ImageFile, DateProblem> Problems, int FilesAnalysed)
{
    public bool HasProblem(ImageFile file) => Problems.ContainsKey(file);

    public int Count(DateProblemKind kind) => Problems.Values.Count(p => p.Kind == kind);

    /// <summary>Returns the report with <paramref name="file"/> removed (e.g. after deletion).</summary>
    public DateReport Without(ImageFile file)
    {
        if (!Problems.ContainsKey(file))
        {
            return this with { FilesAnalysed = Math.Max(0, FilesAnalysed - 1) };
        }

        var problems = new Dictionary<ImageFile, DateProblem>(Problems);
        problems.Remove(file);
        return new DateReport(problems, Math.Max(0, FilesAnalysed - 1));
    }
}

/// <summary>
/// Checks every file's capture date the way the organiser will read it, and reports the
/// files it could not file with confidence: those with no date at all, those it would date
/// only by guessing from their neighbours, those whose date cannot be right, and those
/// already sitting in a Year\Month folder for a different month.
/// </summary>
public sealed class DateChecker
{
    /// <summary>
    /// Dates before this are a camera clock that was never set (1970, 1980 and 2000 are the
    /// usual defaults) rather than a photo: consumer digital cameras barely existed.
    /// </summary>
    public const int EarliestPlausibleYear = 1995;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// <paramref name="livePhotos"/>, when the Live Photo check has run, lets a clip take its
    /// photo's date, as the organiser does.
    /// </summary>
    public Task<DateReport> AnalyseAsync(IReadOnlyList<ImageFile> files, LivePhotoReport? livePhotos, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => AnalyseCoreAsync(files, livePhotos, progress, cancellationToken), cancellationToken);
    }

    private async Task<DateReport> AnalyseCoreAsync(IReadOnlyList<ImageFile> files, LivePhotoReport? livePhotos, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        int n = files.Count;
        var resolved = new ResolvedDate?[n];
        int completed = 0;
        await Parallel.ForAsync(0, n, new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken }, async (i, token) =>
        {
            try
            {
                resolved[i] = await AnalysisCache.Shared.GetOrComputeAsync(files[i], AnalysisCache.CaptureDate, () => CaptureDate.ResolveAsync(files[i]));
            }
            catch (Exception)
            {
                resolved[i] = null; // unreadable: treated as having no date
            }
            progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), n));
        });

        cancellationToken.ThrowIfCancellationRequested();

        var dates = new DateTime?[n];
        var index = new Dictionary<ImageFile, int>(n);
        for (int i = 0; i < n; i++)
        {
            dates[i] = resolved[i]?.Date;
            index[files[i]] = i;
        }

        // A Live Photo clip is filed with its photo, so it has the photo's date.
        if (livePhotos is not null)
        {
            for (int i = 0; i < n; i++)
            {
                if (livePhotos.Clips.TryGetValue(files[i], out var clip) && clip.Photo is { } photo
                    && index.TryGetValue(photo, out int p) && resolved[p]?.Date is { } photoDate)
                {
                    dates[i] = photoDate;
                }
            }
        }

        var inferred = PhotoOrganiser.InferFromNeighbours(files, dates);
        var latest = DateTime.Now.AddDays(1);

        var problems = new Dictionary<ImageFile, DateProblem>();
        for (int i = 0; i < n; i++)
        {
            var file = files[i];
            if (dates[i] is not { } date)
            {
                problems[file] = new DateProblem(DateProblemKind.NoDate, null,
                    $"No capture date: would be filed under {OrganisePlan.UndatedFolder}");
            }
            else if (inferred[i])
            {
                problems[file] = new DateProblem(DateProblemKind.Inferred, date,
                    $"No capture date: would be filed under {date:yyyy}\\{date:MM} by its neighbours' camera numbers");
            }
            else if (date.Year < EarliestPlausibleYear || date > latest)
            {
                problems[file] = new DateProblem(DateProblemKind.Implausible, date,
                    $"Implausible capture date {date:yyyy-MM-dd} ({(date > latest ? "in the future" : "camera clock not set")})");
            }
            else if (FiledUnder(file.Path) is { } folder && (folder.Year != date.Year || folder.Month != date.Month))
            {
                problems[file] = new DateProblem(DateProblemKind.Misfiled, date,
                    $"Taken {date:yyyy-MM-dd} but filed under {folder.Year:0000}\\{folder.Month:00}");
            }
        }

        return new DateReport(problems, n);
    }

    /// <summary>The year and month of the Year\Month folder a file sits directly in, or null when it is not in one.</summary>
    public static (int Year, int Month)? FiledUnder(string path)
    {
        var monthFolder = Path.GetDirectoryName(path);
        var yearFolder = Path.GetDirectoryName(monthFolder);
        string monthName = Path.GetFileName(monthFolder) ?? "";
        string yearName = Path.GetFileName(yearFolder) ?? "";
        return monthName.Length == 2 && yearName.Length == 4
            && int.TryParse(monthName, out int month) && month is >= 1 and <= 12
            && int.TryParse(yearName, out int year) && year is >= 1900 and <= 2100
            ? (year, month)
            : null;
    }
}
