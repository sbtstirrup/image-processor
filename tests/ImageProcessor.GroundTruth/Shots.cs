using ImageProcessor.Analysis;
using ImageProcessor.Imaging;
using ImageProcessor.Scanning;
using SkiaSharp;

namespace ImageProcessor.GroundTruth;

/// <summary>
/// Measures the closer look the similar-shot check takes at a shot and the sharpest of its
/// group (<see cref="ShotComparer"/>): does it pass a second take of the same thing, and does
/// it refuse a take in which something changed. A shot that passes can be sent to the Recycle
/// Bin unseen, so the second matters far more than the first.
/// <list type="bullet">
/// <item>Retakes made from each photograph: saved again, the frame moved by 1% and by 3%, a touch brighter, softer, and all three together. These should pass; one that does not only means a group is left for a person to judge.</item>
/// <item>Changes made from each photograph: the frame moved by 10%, zoomed in, mirrored, much brighter, something a fifth of the width put into it, and each face found in it covered across the eyes. None may pass.</item>
/// <item>The limit, for the record: something a twentieth of the width put into it, well under 1% of the picture and away from any face, is allowed to pass.</item>
/// <item>The similar-shot groups found in all the photographs given (before --take), and what the closer look made of them. Nobody has said which of these are the same shot, so they are counted, not judged.</item>
/// </list>
/// Nothing is written.
/// </summary>
internal static class Shots
{
    private sealed record Outcome(string Kind, bool? MustPass, ShotVerdict Verdict, string File);

    public static int Run(IReadOnlyList<string> files, IReadOnlyList<string> everything)
    {
        var outcomes = new List<Outcome>();
        var gate = new object();
        int withFaces = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, path =>
        {
            // The size faces are looked at: nothing the check sees is lost by starting from it.
            using var whole = ImageDecoder.Decode(path, ShotComparer.FaceDecodeSize);
            if (whole is null || whole.Width < 800 || whole.Height < 800)
            {
                return;
            }

            // The first take is the middle of the photograph, which leaves room to move the frame.
            int marginX = whole.Width / 8, marginY = whole.Height / 8;
            int width = whole.Width - 2 * marginX, height = whole.Height - 2 * marginY;
            SKBitmap Frame(double right, double down)
            {
                var part = new SKBitmap();
                whole.ExtractSubset(part, SKRectI.Create(marginX + (int)(width * right), marginY + (int)(height * down), width, height));
                using (part)
                {
                    return part.Copy();
                }
            }
            SKBitmap Drawn(SKBitmap from, Action<SKCanvas, int, int> draw, SKPaint? paint = null)
            {
                var copy = new SKBitmap(from.Width, from.Height);
                using var canvas = new SKCanvas(copy);
                canvas.DrawBitmap(from, 0, 0, SKSamplingOptions.Default, paint);
                draw(canvas, copy.Width, copy.Height);
                return copy;
            }
            SKBitmap Lit(SKBitmap from, float levels)
            {
                float by = levels / 255f;
                using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix([1, 0, 0, 0, by, 0, 1, 0, 0, by, 0, 0, 1, 0, by, 0, 0, 0, 1, 0]) };
                return Drawn(from, (_, _, _) => { }, paint);
            }
            SKBitmap Softened(SKBitmap from)
            {
                using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(1.5f, 1.5f) };
                return Drawn(from, (_, _, _) => { }, paint);
            }
            SKBitmap Patched(SKBitmap from, float share) => Drawn(from, (canvas, w, h) =>
            {
                // Checks of black and white, so that it shows on any background.
                using var dark = new SKPaint { Color = SKColors.Black };
                using var light = new SKPaint { Color = SKColors.White };
                float side = w * share, check = side / 4;
                for (int i = 0; i < 16; i++)
                {
                    canvas.DrawRect(w * 0.6f + (i % 4) * check, h * 0.55f + (i / 4) * check, check, check, (i % 4 + i / 4) % 2 == 0 ? dark : light);
                }
            });

            using var first = Frame(0, 0);
            byte[] firstBytes = Encode(first, 92);
            using var reference = new ShotReference(ShotReference.FromBytes(firstBytes));
            void Try(string kind, bool? mustPass, SKBitmap picture, int quality = 90)
            {
                var verdict = reference.Judge(ShotReference.FromBytes(Encode(picture, quality)));
                lock (gate) outcomes.Add(new Outcome(kind, mustPass, verdict, path));
            }
            void TryMade(string kind, bool? mustPass, Func<SKBitmap> make)
            {
                using var made = make();
                Try(kind, mustPass, made);
            }

            Try("retake: saved again", true, first, quality: 80);
            TryMade("retake: frame moved 1%", true, () => Frame(0.01, 0.01));
            TryMade("retake: frame moved 3%", true, () => Frame(0.03, -0.02));
            TryMade("retake: 3 levels brighter", true, () => Lit(first, 3));
            TryMade("retake: softer", true, () => Softened(first));
            TryMade("retake: moved 2%, 3 levels darker and softer", true, () =>
            {
                using var moved = Frame(-0.02, 0.01);
                using var lit = Lit(moved, -3);
                return Softened(lit);
            });

            TryMade("change: frame moved 10%", false, () => Frame(0.1, 0.06));
            TryMade("change: zoomed in by a tenth", false, () =>
            {
                var part = new SKBitmap();
                first.ExtractSubset(part, SKRectI.Create(width / 20, height / 20, width - width / 10, height - height / 10));
                using (part)
                {
                    return part.Resize(new SKSizeI(width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }
            });
            TryMade("change: mirrored", false, () =>
            {
                var copy = new SKBitmap(width, height);
                using var canvas = new SKCanvas(copy);
                canvas.Scale(-1, 1, width / 2f, 0);
                canvas.DrawBitmap(first, 0, 0, SKSamplingOptions.Default);
                return copy;
            });
            TryMade("change: 30 levels brighter", false, () => Lit(first, 30));
            TryMade("change: something a fifth of the width put in", false, () => Patched(first, 0.2f));
            TryMade("limit: something a twentieth of the width put in", null, () => Patched(first, 0.05f));

            // Faces big enough for the check to judge, with room to spare: those found in the first
            // take as the check itself reads it. (The detector does not find the same faces in the
            // same picture saved twice, so one found only before saving is one the check never knew of.)
            using var read = ShotReference.FromBytes(firstBytes)(ShotComparer.FaceDecodeSize);
            var faces = (read is null ? null : FaceFinder.Find(read))?.Where(f => f.Width >= 2 * ShotComparer.MinFacePixels).ToList() ?? [];
            if (faces.Count > 0)
            {
                Interlocked.Increment(ref withFaces);
                foreach (var (name, top, tall) in new[] { ("a quarter of the face high", 0.25f, 0.25f), ("an eighth of the face high", 0.32f, 0.125f) })
                {
                    TryMade($"change: every face covered across the eyes, {name}", false, () => Drawn(first, (canvas, _, _) =>
                    {
                        using var bar = new SKPaint { Color = new SKColor(24, 24, 24) };
                        foreach (var face in faces)
                        {
                            canvas.DrawRect(face.Left, face.Top + face.Height * top, face.Width, face.Height * tall, bar);
                        }
                    }));
                }
            }
        });

        Console.WriteLine($"{files.Count} photograph(s) retaken and changed; {withFaces} of them with a face to cover"
            + (FaceFinder.Available ? "." : ": Windows gave no face detector, so nothing can pass and no face was looked for."));
        Console.WriteLine();
        Console.WriteLine($"{"",-66}{"cases",6}{"passed",8}   what the others were called");
        foreach (var kind in outcomes.GroupBy(o => o.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var reasons = kind.Where(o => !o.Verdict.Same).GroupBy(o => o.Verdict.Gap).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {Name(g.Key)}");
            Console.WriteLine($"{kind.Key,-66}{kind.Count(),6}{kind.Count(o => o.Verdict.Same),8}   {string.Join(", ", reasons)}");
        }

        Console.WriteLine();
        Groups(everything);

        var wrong = outcomes.Where(o => o.MustPass == false && o.Verdict.Same).ToList();
        var missed = outcomes.Where(o => o.MustPass == true && !o.Verdict.Same).ToList();
        Console.WriteLine();
        Console.WriteLine($"Retakes not recognised (left for a person to judge): {missed.Count} of {outcomes.Count(o => o.MustPass == true)}.");
        if (wrong.Count == 0)
        {
            Console.WriteLine($"Nothing that must never happen did: none of {outcomes.Count(o => o.MustPass == false)} changed takes passed as the same shot.");
            return 0;
        }
        Console.WriteLine($"FAILED: {wrong.Count} passed as the same shot and must not:");
        foreach (var o in wrong.Take(40))
        {
            Console.WriteLine($"  {o.Kind}: {o.File} (frame moved {o.Verdict.Shift:P1}, least alike part {o.Verdict.Likeness:F2}, {o.Verdict.Faces} face(s), least alike {o.Verdict.FaceLikeness:F2})");
        }
        return 1;
    }

    /// <summary>Runs the similar-shot check itself over the photographs and counts what the closer look said.</summary>
    private static void Groups(IReadOnlyList<string> everything)
    {
        var listed = everything
            .Select(path => new FileInfo(path))
            .Where(info => info.Exists)
            .Select(info => new ImageFile(info.FullName, info.Name, info.Length, info.LastWriteTime))
            .ToList();
        var duplicates = new DuplicateFinder().FindAsync(listed, null, CancellationToken.None).GetAwaiter().GetResult();
        var report = new SimilarShotFinder().FindAsync(listed, duplicates, null, CancellationToken.None).GetAwaiter().GetResult();

        var looks = report.Matches.Values.Where(m => !m.IsSharpest).Select(m => m.Look).ToList();
        Console.WriteLine($"Among all {listed.Count} photograph(s) given: {report.Groups.Count} group(s) of similar shots, "
            + $"{report.Groups.Count(g => g.Matching)} of them with every shot the same as the sharpest "
            + $"({report.Groups.Where(g => g.Matching).Sum(g => g.Files.Count - 1)} shot(s) that could go unseen).");
        if (looks.Count > 0)
        {
            Console.WriteLine($"  The {looks.Count} shot(s) compared with the sharpest of their group: "
                + string.Join(", ", looks.GroupBy(l => l?.Gap ?? ShotGap.NotCompared).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {Name(g.Key)}")) + ".");
        }
    }

    private static string Name(ShotGap gap) => new ShotVerdict(gap).Describe();

    private static byte[] Encode(SKBitmap bitmap, int quality)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }
}
