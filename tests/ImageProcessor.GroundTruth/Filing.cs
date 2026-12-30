using ImageProcessor.Analysis;
using ImageProcessor.Imaging;
using ImageProcessor.Organising;
using ImageProcessor.Scanning;
using SkiaSharp;

namespace ImageProcessor.GroundTruth;

/// <summary>
/// Measures the move of a selection to the upload folder (<see cref="PhotoOrganiser"/>) against
/// a folder whose right answers are known because it was made here: copies of dated
/// photographs numbered as a camera numbers them, and among them files with no date of their
/// own (one between dated neighbours, one far from any), a file dated by a Takeout sidecar, a
/// Live Photo clip, and a second file of the same name in another folder.
/// <list type="bullet">
/// <item>Whatever is selected, each selected file must be filed where the move of everything would file it.</item>
/// <item>Moving a selection must move those files and their sidecars whole, and nothing else.</item>
/// </list>
/// The photographs given are only read. The folder is made under the temporary folder and
/// removed afterwards.
/// </summary>
internal static class Filing
{
    private const int MostPhotographs = 24;

    public static int Run(IReadOnlyList<string> photographs)
    {
        var dated = photographs
            .Select(p => (Path: p, Taken: CaptureDate.ParseExif(ExifReader.Read(p)?.DateTimeOriginal)))
            .Where(p => p.Taken is not null)
            .Take(MostPhotographs)
            .ToList();
        if (dated.Count < 6)
        {
            Console.WriteLine("Give at least six JPEG photographs that carry the date they were taken.");
            return 2;
        }

        string root = Path.Combine(Path.GetTempPath(), "image-processor-filing-" + Guid.NewGuid().ToString("N")[..8]);
        string source = Path.Combine(root, "source"), upload = Path.Combine(root, "upload");
        Directory.CreateDirectory(Path.Combine(source, "other"));
        try
        {
            return Check(dated, source, upload);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { Console.WriteLine($"Could not remove {root}."); }
        }
    }

    private static string Month(DateTime taken) => Path.Combine(taken.Year.ToString("0000"), taken.Month.ToString("00"));

    private static int Check(List<(string Path, DateTime? Taken)> dated, string source, string upload)
    {
        // What each file made here must be filed under, by its path relative to the folder.
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // The photographs, on every fourth number from 1000, as a camera numbers what it keeps.
        for (int i = 0; i < dated.Count; i++)
        {
            string name = $"IMG_{1000 + 4 * i}.jpg";
            File.Copy(dated[i].Path, Path.Combine(source, name));
            expected[name] = Month(dated[i].Taken!.Value);
        }

        // No date of its own, one number above the second photograph: dated by that neighbour,
        // the nearer of the two, even when the neighbour is not being moved.
        Undated(Path.Combine(source, "IMG_1005.jpg"));
        expected["IMG_1005.jpg"] = Month(dated[1].Taken!.Value);
        // No date and no neighbour within reach.
        Undated(Path.Combine(source, "IMG_1900.jpg"));
        expected["IMG_1900.jpg"] = OrganisePlan.UndatedFolder;
        // No date, and not a camera's name.
        Undated(Path.Combine(source, "holiday.jpg"));
        expected["holiday.jpg"] = OrganisePlan.UndatedFolder;
        // Dated by a Takeout sidecar, which has to go with it.
        var sidecarDate = new DateTime(2009, 7, 15, 12, 0, 0, DateTimeKind.Local);
        Undated(Path.Combine(source, "takeout.jpg"));
        File.WriteAllText(Path.Combine(source, "takeout.jpg.json"),
            $"{{\"photoTakenTime\":{{\"timestamp\":\"{new DateTimeOffset(sidecarDate).ToUnixTimeSeconds()}\"}}}}");
        expected["takeout.jpg"] = Month(sidecarDate);
        // A Live Photo clip, which takes its photo's date. It is never opened: it has no date to find.
        File.WriteAllBytes(Path.Combine(source, "IMG_1008.mov"), new byte[2048]);
        expected["IMG_1008.mov"] = Month(dated[2].Taken!.Value);
        // The first photograph again under the same name in another folder: the two clash at the destination.
        File.Copy(dated[0].Path, Path.Combine(source, "other", "IMG_1000.jpg"));
        expected[Path.Combine("other", "IMG_1000.jpg")] = Month(dated[0].Taken!.Value);

        var files = Scan(source);
        var byName = files.ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
        var livePhotos = new LivePhotoReport(
            new Dictionary<ImageFile, LivePhotoClip> { [byName["IMG_1008.mov"]] = new(byName["IMG_1008.jpg"], TimeSpan.FromSeconds(3), HasLivePhotoMarker: true) },
            VideosAnalysed: 1, VideosUnreadable: 0);
        var failures = new List<string>();

        // The plan for everything, against what was made.
        var whole = PhotoOrganiser.PlanAsync(files, livePhotos, null, CancellationToken.None).GetAwaiter().GetResult();
        var wholeByFile = whole.Moves.ToDictionary(m => m.File);
        foreach (var move in whole.Moves)
        {
            if (move.RelativeFolder != expected[move.File.RelativePath])
            {
                failures.Add($"everything: {move.File.RelativePath} planned for {move.RelativeFolder}, belongs in {expected[move.File.RelativePath]}");
            }
        }
        if (!wholeByFile[byName["IMG_1005.jpg"]].Inferred)
        {
            failures.Add("everything: IMG_1005.jpg is not said to be dated by its neighbours");
        }

        // Selections: each file alone, every third, the files with no date of their own, and halves picked at random.
        var selections = new List<(string Name, List<ImageFile> Files)>();
        selections.AddRange(files.Select(f => ($"only {f.RelativePath}", new List<ImageFile> { f })));
        for (int phase = 0; phase < 3; phase++)
        {
            selections.Add(($"every third from {phase}", files.Where((_, i) => i % 3 == phase).ToList()));
        }
        selections.Add(("those with no date of their own", new[] { "IMG_1005.jpg", "IMG_1900.jpg", "holiday.jpg", "takeout.jpg", "IMG_1008.mov" }.Select(n => byName[n]).ToList()));
        var random = new Random(12345);
        for (int n = 0; n < 20; n++)
        {
            selections.Add(($"random half {n + 1}", files.Where(_ => random.Next(2) == 0).ToList()));
        }
        selections.Add(("everything, as a selection", files.ToList()));

        int planned = 0;
        foreach (var (name, selected) in selections.Where(s => s.Files.Count > 0))
        {
            // Given in reverse, since the order things were selected in must not matter.
            var plan = PhotoOrganiser.PlanAsync(files, Enumerable.Reverse(selected).ToList(), livePhotos, null, CancellationToken.None).GetAwaiter().GetResult();
            planned++;
            if (!plan.Moves.Select(m => m.File).ToHashSet().SetEquals(selected) || plan.Moves.Count != selected.Count)
            {
                failures.Add($"{name}: the plan moves {plan.Moves.Count} file(s), {selected.Count} were selected");
            }
            foreach (var move in plan.Moves)
            {
                var all = wholeByFile[move.File];
                if (move.RelativeFolder != all.RelativeFolder || move.Taken != all.Taken || move.Inferred != all.Inferred)
                {
                    failures.Add($"{name}: {move.File.RelativePath} planned for {move.RelativeFolder} (dated {move.Taken:yyyy-MM-dd HH:mm:ss}{(move.Inferred ? ", by its neighbours" : "")}), the move of everything puts it in {all.RelativeFolder} (dated {all.Taken:yyyy-MM-dd HH:mm:ss}{(all.Inferred ? ", by its neighbours" : "")})");
                }
            }
        }

        // Carry one out: both files called IMG_1000, the undated ones, the sidecar's file, the clip without its photo.
        var moving = new[] { "IMG_1000.jpg", Path.Combine("other", "IMG_1000.jpg"), "IMG_1005.jpg", "IMG_1900.jpg", "takeout.jpg", "IMG_1008.mov", "IMG_1012.jpg" }
            .Select(n => byName[n]).ToList();
        var before = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToDictionary(p => p, Hash, StringComparer.OrdinalIgnoreCase);
        var told = new List<ImageFile>();
        var selectedPlan = PhotoOrganiser.PlanAsync(files, moving, livePhotos, null, CancellationToken.None).GetAwaiter().GetResult();
        var result = PhotoOrganiser.ExecuteAsync(selectedPlan, upload, told.Add, null, CancellationToken.None).GetAwaiter().GetResult();
        if (result.Moved != moving.Count || result.Failures.Count > 0 || result.Cancelled || !told.ToHashSet().SetEquals(moving))
        {
            failures.Add($"the move: {result.Moved} of {moving.Count} moved, {result.Failures.Count} failed{(result.Failures.Count > 0 ? $" (first: {result.Failures[0].Error})" : "")}, {told.Count} reported");
        }

        var arrived = Directory.Exists(upload)
            ? Directory.EnumerateFiles(upload, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(upload, p), Hash, StringComparer.OrdinalIgnoreCase)
            : [];
        var wanted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in moving)
        {
            string name = Path.GetFileName(file.Path);
            string at = Path.Combine(expected[file.RelativePath], name);
            if (wanted.ContainsKey(at)) at = Path.Combine(expected[file.RelativePath], $"{Path.GetFileNameWithoutExtension(name)} (2){Path.GetExtension(name)}");
            wanted[at] = before[file.Path];
        }
        wanted[Path.Combine(expected["takeout.jpg"], "takeout.jpg.json")] = before[Path.Combine(source, "takeout.jpg.json")];
        foreach (var (at, hash) in wanted)
        {
            if (!arrived.TryGetValue(at, out var found)) failures.Add($"the move: nothing arrived at {at}");
            else if (found != hash) failures.Add($"the move: {at} is not the file that was sent");
        }
        foreach (string extra in arrived.Keys.Where(k => !wanted.ContainsKey(k)))
        {
            failures.Add($"the move: {extra} arrived and was not selected");
        }

        var gone = moving.Select(f => f.Path).Append(Path.Combine(source, "takeout.jpg.json")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var after = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToDictionary(p => p, Hash, StringComparer.OrdinalIgnoreCase);
        foreach (var (path, hash) in before)
        {
            bool still = after.TryGetValue(path, out var now);
            if (gone.Contains(path) && still) failures.Add($"the move: {Path.GetRelativePath(source, path)} was selected and is still there");
            if (!gone.Contains(path) && !still) failures.Add($"the move: {Path.GetRelativePath(source, path)} was not selected and has gone");
            if (!gone.Contains(path) && still && now != hash) failures.Add($"the move: {Path.GetRelativePath(source, path)} was not selected and has changed");
        }

        Console.WriteLine($"{files.Count} files made from {dated.Count} photographs: {files.Count(f => expected[f.RelativePath] != OrganisePlan.UndatedFolder)} with a month to go to, {files.Count(f => expected[f.RelativePath] == OrganisePlan.UndatedFolder)} with none.");
        Console.WriteLine($"{planned} selections planned, each against the plan for everything.");
        Console.WriteLine($"One selection of {moving.Count} moved: {arrived.Count} files arrived (a sidecar among them), {after.Count} of {before.Count} left behind.");
        Console.WriteLine();
        if (failures.Count == 0)
        {
            Console.WriteLine("Nothing that must never happen did: every selected file was filed where the move of everything files it, and only what was selected moved.");
            return 0;
        }
        Console.WriteLine($"{failures.Count} FAILURE(S):");
        foreach (string failure in failures) Console.WriteLine("  " + failure);
        return 1;
    }

    /// <summary>A small picture with no date in it or beside it.</summary>
    private static void Undated(string path)
    {
        using var bitmap = new SKBitmap(96, 64);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(90, 140, 200));
            using var paint = new SKPaint { Color = new SKColor(240, 220, 120) };
            canvas.DrawCircle(30, 30, 18 + path.Length % 7, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static List<ImageFile> Scan(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(p => FolderScanner.KindOf(p) is not null)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(p => new ImageFile(p, Path.GetRelativePath(folder, p), new FileInfo(p).Length, File.GetLastWriteTime(p), FolderScanner.KindOf(p)!.Value))
            .ToList();

    private static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
}
