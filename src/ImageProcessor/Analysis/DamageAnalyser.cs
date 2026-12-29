using ImageProcessor.Imaging;
using ImageProcessor.Scanning;
using SkiaSharp;

namespace ImageProcessor.Analysis;

public enum RestoreMethod
{
    /// <summary>The whole picture is in the file; only what surrounds it is wrong.</summary>
    Whole,
    /// <summary>The rows of the picture that are sound, from the top down, exactly as stored.</summary>
    SoundPart,
    /// <summary>A picture stored in passes, ended where its data goes wrong: the whole frame, with whatever detail the surviving passes hold.</summary>
    SurvivingPasses,
    /// <summary>The small copy of the whole picture the camera stored in the metadata.</summary>
    Preview,
    /// <summary>
    /// The whole frame: every stretch of real picture data in the file put in its place, including
    /// what follows a gap, and the rest filled in from the camera's preview.
    /// </summary>
    Rebuilt,
}

/// <summary>One way a damaged file can be turned into a picture that opens.</summary>
public sealed record RestoreOption(RestoreMethod Method, JpegPicture Picture, int Width, int Height, string Description)
{
    /// <summary>For <see cref="RestoreMethod.Rebuilt"/>: what goes where.</summary>
    public JpegRebuildPlan? Plan { get; init; }

    /// <summary>Appended to the file name of the restored copy.</summary>
    public string Suffix => Method switch { RestoreMethod.Preview => "_preview", RestoreMethod.Rebuilt => "_rebuilt", _ => "_restored" };
}

/// <summary>What is wrong with one file, and the ways of restoring it, the recommended one first.</summary>
public sealed record DamageFinding(ImageFile File, string Diagnosis, IReadOnlyList<RestoreOption> Options)
{
    public bool CanRestore => Options.Count > 0;
}

/// <summary>
/// Works out what is wrong with a damaged JPEG and what can be got back from it, and writes
/// the restored copy. Nothing here invents picture: a restored copy holds only bytes that were
/// in the damaged file, re-wrapped so that they open.
/// <list type="bullet">
/// <item>A file that stops early, or runs on into blank or foreign data, keeps the rows above
/// the fault at full size, bit for bit (<see cref="JpegInspector.CopyGoodRows"/>).</item>
/// <item>A picture stored in passes is ended where its data goes wrong, which leaves the whole
/// frame with the detail of the passes that survived.</item>
/// <item>The preview the camera stored in the metadata is usually intact, being at the very
/// start of the file: a small copy of the whole picture, for when little of the real one is left.</item>
/// </list>
/// </summary>
public static class DamageAnalyser
{
    /// <summary>Below this share of the picture, the camera's preview of the whole scene is offered first.</summary>
    private const double PreferPreviewBelow = 0.5;

    /// <summary>A preview smaller than this is a postage stamp, not worth offering.</summary>
    private const int MinPreviewSide = 120;

    /// <summary>A preview this small is still enough to place recovered data by and to fill in from.</summary>
    private const int MinGuideSide = 96;

    /// <summary>Files larger than this are not JPEG photographs.</summary>
    private const long MaxFileBytes = 512L * 1024 * 1024;

    public static bool IsJpegName(string path) =>
        Path.GetExtension(path) is { } e && (e.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || e.Equals(".jpeg", StringComparison.OrdinalIgnoreCase));

    public static Task<IReadOnlyList<DamageFinding>> AnalyseAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<DamageFinding>>(() =>
        {
            var findings = new DamageFinding[files.Count];
            int completed = 0;
            Parallel.For(0, files.Count, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                findings[i] = Analyse(files[i]);
                progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), files.Count));
            });
            return findings;
        }, cancellationToken);

    public static DamageFinding Analyse(ImageFile file)
    {
        byte[] data;
        try
        {
            if (new FileInfo(file.Path).Length > MaxFileBytes)
            {
                return new DamageFinding(file, "Too large to be a photograph.", []);
            }
            data = File.ReadAllBytes(file.Path);
        }
        catch (Exception ex)
        {
            return new DamageFinding(file, $"Cannot open: {ex.Message}", []);
        }
        return Analyse(file, data);
    }

    public static DamageFinding Analyse(ImageFile file, byte[] data)
    {
        if (data.Length == 0)
        {
            return new DamageFinding(file, "The file is empty.", []);
        }

        var main = JpegInspector.Inspect(data);
        var embedded = JpegInspector.FindEmbedded(data, main);
        if (main is not null)
        {
            main = JpegInspector.MatchPreview(data, main, Guide(main, embedded)); // part of another picture reads as sound
        }
        var options = new List<RestoreOption>();
        string diagnosis;

        if (main is null)
        {
            diagnosis = LeadingBlankBytes(data) >= 512
                ? $"The first {Size(LeadingBlankBytes(data))} of the file is blank, so the picture's header is lost and its data cannot be read."
                : data.Length > 1 && data[0] == 0xFF && data[1] == 0xD8
                    ? "The picture's header is damaged, so its data cannot be read."
                    : IsJpegName(file.Path) ? "Not a JPEG picture, whatever its name says." : "Not a JPEG picture: only those can be restored.";
        }
        else if (main.Complete && main.Ended)
        {
            bool extra = main.Offset > 0 || main.End < data.Length;
            diagnosis = "The picture's data is all there and sound" + (extra ? ", with other data around it." : ".");
            if (extra)
            {
                options.Add(new RestoreOption(RestoreMethod.Whole, main, main.Width, main.Height,
                    $"Whole picture ({main.Width:N0} x {main.Height:N0}), without the data around it"));
            }
        }
        else if (main.Complete)
        {
            diagnosis = "The whole picture is there; the file stops just short of its end mark.";
            options.Add(new RestoreOption(RestoreMethod.SoundPart, main, main.Width, main.Height,
                $"Whole picture ({main.Width:N0} x {main.Height:N0}), exactly as stored"));
        }
        else if (main.Walked)
        {
            string fault = main.Problem switch
            {
                JpegInspector.StopsEarly => "The file stops early",
                JpegInspector.BlankPart => $"The file is blank from {Share(main.ProblemOffset, data.Length)} of the way through",
                JpegInspector.OtherPicture => $"From {Share(main.ProblemOffset, data.Length)} of the way through, the file holds part of another picture",
                _ => $"The data stops being this picture's {Share(main.ProblemOffset, data.Length)} of the way through the file",
            };
            if (main.GoodRows > 0)
            {
                diagnosis = $"{fault}: the top {Share(main.GoodHeight, main.Height)} of the picture is sound ({main.GoodHeight:N0} of {main.Height:N0} rows).";
                options.Add(new RestoreOption(RestoreMethod.SoundPart, main, main.Width, main.GoodHeight,
                    $"Top {Share(main.GoodHeight, main.Height)} of the picture ({main.Width:N0} x {main.GoodHeight:N0}), exactly as stored"));
            }
            else
            {
                diagnosis = $"{fault}: none of the picture is sound.";
            }
        }
        else
        {
            string kind = main.Progressive ? "The picture is stored in passes and its" : "The picture's";
            diagnosis = $"{kind} data goes wrong {Share(main.ProblemOffset, data.Length)} of the way through the file.";
            if (main.End > main.DataStart)
            {
                options.Add(new RestoreOption(RestoreMethod.SurvivingPasses, main, main.Width, main.Height,
                    $"Whole frame ({main.Width:N0} x {main.Height:N0}) from the data that survives; some detail may be missing"));
            }
        }

        // The largest embedded picture: whole if there is one, else its sound part.
        var preview = embedded.FirstOrDefault(p => p.Complete && p.Ended && Math.Min(p.Width, p.Height) >= MinPreviewSide);
        if (preview is not null && (main is null || preview.Pixels < main.Pixels))
        {
            string what = main is null ? "A picture found inside the file" : "The camera's small preview of the whole picture";
            var option = new RestoreOption(RestoreMethod.Preview, preview, preview.Width, preview.Height, $"{what} ({preview.Width:N0} x {preview.Height:N0})");
            bool preferred = options.Count == 0 || options[0].Method == RestoreMethod.SoundPart && main!.GoodFraction < PreferPreviewBelow;
            options.Insert(preferred ? 0 : options.Count, option);
        }
        else if (main is null && embedded.FirstOrDefault(p => p.Walked && p.GoodFraction >= PreferPreviewBelow && Math.Min(p.Width, p.GoodHeight) >= MinPreviewSide) is { } part)
        {
            options.Add(new RestoreOption(RestoreMethod.SoundPart, part, part.Width, part.GoodHeight,
                $"Top {Share(part.GoodHeight, part.Height)} of a picture found inside the file ({part.Width:N0} x {part.GoodHeight:N0})"));
        }

        // The whole frame, when there is more to put in it than the sound part alone: picture
        // data found after a gap, or at least the preview to fill the rest from.
        if (main is { Walked: true, Complete: false })
        {
            var guide = Guide(main, embedded);
            JpegRebuildPlan? plan = null;
            try
            {
                plan = JpegInspector.PlanRebuild(data, main, guide);
            }
            catch (Exception)
            {
                // Data damaged in a way the reading did not allow for: the other ways still stand.
            }
            bool found = plan is { RecoveredUnits: > 0 };
            if (plan is not null && (found || plan is { Preview: not null, SoundUnits: > 0 }))
            {
                string size = $"{main.Width:N0} x {main.Height:N0}";
                string rest = plan.Preview is not null ? "the rest from the camera's preview, enlarged" : "the rest left grey";
                string description = found
                    ? $"Whole frame ({size}): {Share(plan.SoundUnits + plan.RecoveredUnits, plan.TotalUnits)} real picture, {Share(plan.RecoveredUnits, plan.TotalUnits)} of the frame from after the gap{(plan.ToneGuessed ? " (brightness guessed)" : plan.PlacementApproximate ? " (position approximate)" : "")}, {rest}"
                    : $"Whole frame ({size}): the top {Share(plan.SoundUnits, plan.TotalUnits)} real picture, {rest}";
                var option = new RestoreOption(RestoreMethod.Rebuilt, main, main.Width, main.Height, description) { Plan = plan };
                if (found)
                {
                    diagnosis += $" More of the picture ({Share(plan.RecoveredUnits, plan.TotalUnits)} of the frame) is in the file after the gap.";
                }
                options.Insert(0, option); // the first choice whenever it can be made
            }
        }

        return new DamageFinding(file, diagnosis, options);
    }

    /// <summary>The camera's preview of <paramref name="main"/>, to place recovered data by and to fill in from.</summary>
    private static JpegPicture? Guide(JpegPicture main, IReadOnlyList<JpegPicture> embedded) =>
        embedded.FirstOrDefault(p => p.Complete && p.Ended && p.Pixels < main.Pixels && Math.Min(p.Width, p.Height) >= MinGuideSide);

    /// <summary>
    /// For the thorough check: null when the JPEG at <paramref name="path"/> reads soundly to
    /// its last row (or is not something this can judge), otherwise what is wrong. A decoder
    /// cannot be asked this, because it draws foreign data as noise and reports success.
    /// </summary>
    public static string? Probe(string path)
    {
        var info = new FileInfo(path);
        if (info.Length is 0 or > MaxFileBytes)
        {
            return null;
        }
        byte[] data = File.ReadAllBytes(path);
        var picture = JpegInspector.Inspect(data);
        if (picture is { Walked: true, Complete: true })
        {
            picture = JpegInspector.MatchPreview(data, picture, Guide(picture, JpegInspector.FindEmbedded(data, picture)));
        }
        if (picture is null || picture.Complete || !picture.Walked)
        {
            return null;
        }
        return picture.Problem switch
        {
            JpegInspector.OtherPicture => "Damaged: part of the file is another picture's data, and shows as a band of the wrong picture",
            JpegInspector.StopsEarly => "Truncated: only part of the image can be shown",
            JpegInspector.BlankPart => "Damaged: part of the file is blank, and the picture below that point is lost",
            _ => "Damaged: part of the file is not this picture's data, and shows as noise",
        };
    }

    /// <summary>
    /// The thorough check over <paramref name="files"/>: the ones whose data is damaged, each
    /// with what is wrong. Remembered per file, so a second run reads only new or changed files.
    /// </summary>
    public static Task<IReadOnlyDictionary<ImageFile, string>> FindHiddenAsync(IReadOnlyList<ImageFile> files, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyDictionary<ImageFile, string>>(() =>
        {
            var reasons = new string?[files.Count];
            int completed = 0;
            Parallel.For(0, files.Count, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                try
                {
                    reasons[i] = AnalysisCache.Shared.GetOrCompute(files[i], AnalysisCache.JpegData, () => Probe(files[i].Path));
                }
                catch (Exception)
                {
                    reasons[i] = null; // could not be read just now: not evidence of damage
                }
                progress?.Report(new AnalysisProgress(Interlocked.Increment(ref completed), files.Count));
            });
            cancellationToken.ThrowIfCancellationRequested();

            var found = new Dictionary<ImageFile, string>();
            for (int i = 0; i < files.Count; i++)
            {
                if (reasons[i] is { } reason)
                {
                    found[files[i]] = reason;
                }
            }
            return found;
        }, cancellationToken);

    /// <summary>
    /// Tints the parts of a rebuilt picture that did not simply carry on from the start of the
    /// file: orange where it was filled in from the preview, blue where real picture data was
    /// put back from after a gap. For a decoded copy of any size that is still the way up it
    /// is stored (see <see cref="ImageDecoder.Decode(byte[], int, out bool, CancellationToken, Action{SKBitmap}?)"/>).
    /// </summary>
    public static void Tint(SKBitmap bitmap, JpegRebuildPlan plan)
    {
        if (plan.UnitsAcross <= 0 || plan.Picture.Width <= 0 || plan.Picture.Height <= 0)
        {
            return;
        }
        using var canvas = new SKCanvas(bitmap);
        using var filled = new SKPaint { Color = new SKColor(255, 140, 0, 90) };
        using var recovered = new SKPaint { Color = new SKColor(0, 140, 255, 60) };
        float sx = (float)bitmap.Width / plan.Picture.Width, sy = (float)bitmap.Height / plan.Picture.Height;
        float w = plan.UnitWidth * sx, h = plan.UnitHeight * sy;
        int across = plan.UnitsAcross;

        void Paint(int from, int to, SKPaint paint)
        {
            // A stretch of units, row by row: part of a row, whole rows, part of a row.
            for (int unit = from; unit < to;)
            {
                int row = unit / across, column = unit % across;
                if (column == 0 && to - unit >= across)
                {
                    int rows = (to - unit) / across;
                    canvas.DrawRect(0, row * h, across * w, rows * h, paint);
                    unit += rows * across;
                }
                else
                {
                    int end = Math.Min(to, (row + 1) * across);
                    canvas.DrawRect(column * w, row * h, (end - unit) * w, h, paint);
                    unit = end;
                }
            }
        }

        int at = 0;
        foreach (var part in plan.Parts)
        {
            Paint(at, part.FirstUnit, filled);
            if (part.Recovered) Paint(part.FirstUnit, part.FirstUnit + part.Count, recovered);
            at = part.FirstUnit + part.Count;
        }
        Paint(at, plan.TotalUnits, filled);
    }

    /// <summary>
    /// The bytes of the restored picture, or null if they cannot be made or do not open as a
    /// complete picture of the size promised. <paramref name="data"/> is the damaged file as
    /// it was when analysed.
    /// </summary>
    public static byte[]? Build(byte[] data, RestoreOption option)
    {
        var picture = option.Picture;
        if (picture.Offset >= data.Length || picture.End > data.Length)
        {
            return null; // not the file that was analysed
        }

        // Proof before anything is written: it must decode, completely, at the size promised.
        try
        {
            byte[]? restored = option.Method switch
            {
                RestoreMethod.Whole => data[picture.Offset..picture.End],
                RestoreMethod.SoundPart => JpegInspector.CopyGoodRows(data, picture),
                RestoreMethod.SurvivingPasses => [.. data.AsSpan(picture.Offset, picture.End - picture.Offset), 0xFF, 0xD9],
                RestoreMethod.Preview => WithMetadata(data, picture),
                RestoreMethod.Rebuilt => option.Plan is null ? null : JpegInspector.Rebuild(data, option.Plan),
                _ => null,
            };
            if (restored is null)
            {
                return null;
            }

            using var bitmap = ImageDecoder.Decode(restored, 0, out bool complete);
            bool sized = bitmap is not null && Math.Max(bitmap.Width, bitmap.Height) == Math.Max(option.Width, option.Height)
                && Math.Min(bitmap.Width, bitmap.Height) == Math.Min(option.Width, option.Height);
            return sized && complete ? restored : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the restored copy beside the damaged file, as its name with
    /// <see cref="RestoreOption.Suffix"/> added, and returns the new file's path. The damaged
    /// file is only read. Throws if the copy cannot be made or does not open.
    /// </summary>
    public static string Restore(DamageFinding finding, RestoreOption option)
    {
        string source = finding.File.Path;
        var restored = Build(File.ReadAllBytes(source), option)
            ?? throw new InvalidDataException("the restored copy would not open as a complete picture, so nothing was written");

        string folder = Path.GetDirectoryName(source)!;
        string name = Path.GetFileNameWithoutExtension(source) + option.Suffix;
        string target = Path.Combine(folder, name + ".jpg");
        for (int n = 2; File.Exists(target); n++)
        {
            target = Path.Combine(folder, $"{name} ({n}).jpg");
        }

        // CreateNew: never over a file that appeared in the meantime.
        using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(restored);
        }
        File.SetLastWriteTime(target, finding.File.LastWriteTime);
        return target;
    }

    /// <summary>
    /// The embedded preview as a file of its own. A preview carries no metadata, so the
    /// camera's is copied in from the file it was found in when that survives: the capture
    /// date is what files the picture under its year and month.
    /// </summary>
    private static byte[] WithMetadata(byte[] data, JpegPicture preview)
    {
        var bytes = data.AsSpan(preview.Offset, preview.End - preview.Offset);
        var main = JpegInspector.Inspect(data);
        bool inside = main is not null && main.ExifLength > 0 && preview.ExifLength == 0
            && main.ExifOffset + main.ExifLength <= data.Length;
        if (!inside)
        {
            return bytes.ToArray();
        }
        return [.. bytes[..2], .. data.AsSpan(main!.ExifOffset, main.ExifLength), .. bytes[2..]];
    }

    private static int LeadingBlankBytes(byte[] data)
    {
        int i = data.AsSpan().IndexOfAnyExcept((byte)0);
        return i < 0 ? data.Length : i;
    }

    private static string Share(long part, long whole)
    {
        double share = whole > 0 ? 100.0 * part / whole : 0;
        // Never "100%" for something that is not all there.
        return part < whole && share > 99 ? "99%" : $"{share:0}%";
    }

    private static string Size(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024):N0} KB";
}
