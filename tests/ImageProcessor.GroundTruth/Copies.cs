using ImageProcessor.Analysis;
using ImageProcessor.Scanning;
using SkiaSharp;

namespace ImageProcessor.GroundTruth;

/// <summary>
/// Measures the closer look the duplicate check takes at two pictures its hashes call alike
/// (<see cref="PictureLook"/>): does it pass a copy, and does it refuse everything else.
/// <list type="bullet">
/// <item>Copies made from each photograph: saved again at three qualities, at half and a quarter of the size, and as a PNG. These should pass; one that does not only means a pair is left for a person to judge.</item>
/// <item>Edits made from each photograph: brighter, warmer, grey, cropped, captioned, something stuck on. None may pass.</item>
/// <item>Neighbours: photographs among all those given (before --take) taken at different moments, up to ten seconds apart, that the hashes would nevertheless pair. None may pass.</item>
/// </list>
/// Nothing is written.
/// </summary>
internal static class Copies
{
    private sealed record Outcome(string Kind, bool MustPass, bool Passed, LookDifference Difference, string File);

    public static int Run(IReadOnlyList<string> files, IReadOnlyList<string> everything)
    {
        var outcomes = new List<Outcome>();
        var gate = new object();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, path =>
        {
            using var full = SKBitmap.Decode(path);
            if (full is null)
            {
                return;
            }

            // The photograph as these pixels, with no orientation tag to turn one side and not the other.
            if (PictureLook.Read(Encode(full, SKEncodedImageFormat.Jpeg, 97)) is not { } reference)
            {
                return;
            }
            void Try(string kind, bool mustPass, SKBitmap picture, SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg, int quality = 90)
            {
                if (PictureLook.Read(Encode(picture, format, quality)) is { } look)
                {
                    var difference = reference.CompareTo(look);
                    lock (gate) outcomes.Add(new Outcome(kind, mustPass, difference.None || difference.Slight, difference, path));
                }
            }
            SKBitmap Scaled(SKBitmap from, double scale) => from.Resize(new SKSizeI((int)(from.Width * scale), (int)(from.Height * scale)), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            SKBitmap Drawn(Action<SKCanvas, int, int> draw)
            {
                var copy = full.Copy();
                using var canvas = new SKCanvas(copy);
                draw(canvas, copy.Width, copy.Height);
                return copy;
            }
            SKBitmap Filtered(float[] matrix) => Drawn((canvas, _, _) =>
            {
                using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix(matrix) };
                canvas.DrawBitmap(full, 0, 0, SKSamplingOptions.Default, paint);
            });
            SKBitmap Cropped(double left, double top, double width, double height)
            {
                var crop = new SKBitmap();
                full.ExtractSubset(crop, SKRectI.Create((int)(full.Width * left), (int)(full.Height * top), (int)(full.Width * width), (int)(full.Height * height)));
                return crop;
            }

            Try("copy: saved again, quality 90", true, full, quality: 90);
            Try("copy: saved again, quality 70", true, full, quality: 70);
            Try("copy: saved again, quality 40", true, full, quality: 40);
            using (var half = Scaled(full, 0.5))
            {
                Try("copy: half size", true, half, quality: 85);
                Try("copy: half size, PNG", true, half, SKEncodedImageFormat.Png, 100);
            }
            using (var quarter = Scaled(full, 0.25))
            {
                Try("copy: quarter size", true, quarter, quality: 75);
            }

            var edits = new (string Name, Func<SKBitmap> Make)[]
            {
                ("brighter by 4%", () => Drawn((canvas, w, h) => { using var paint = new SKPaint { Color = new SKColor(255, 255, 255, 10) }; canvas.DrawRect(0, 0, w, h, paint); })),
                ("warmer by 6%", () => Filtered([1.06f, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, .94f, 0, 0, 0, 0, 0, 1, 0])),
                ("made grey", () => Filtered([.299f, .587f, .114f, 0, 0, .299f, .587f, .114f, 0, 0, .299f, .587f, .114f, 0, 0, 0, 0, 0, 1, 0])),
                ("2% cropped off each side", () => Cropped(0.02, 0.02, 0.96, 0.96)),
                ("3% cropped off the bottom", () => Cropped(0, 0, 1, 0.97)),
                ("a caption written on it", () => Drawn((canvas, w, h) =>
                {
                    using var back = new SKPaint { Color = SKColors.Black };
                    using var paint = new SKPaint { Color = SKColors.Yellow };
                    using var font = new SKFont(SKTypeface.Default, h * 0.04f);
                    canvas.DrawRect(w * 0.29f, h * 0.86f, w * 0.42f, h * 0.06f, back);
                    canvas.DrawText("Happy birthday 2014", w * 0.3f, h * 0.9f, SKTextAlign.Left, font, paint);
                })),
                ("a patch 3% of the width stuck on", () => Drawn((canvas, w, h) =>
                {
                    // Half black and half white, so that it shows on any background.
                    using var dark = new SKPaint { Color = SKColors.Black };
                    using var light = new SKPaint { Color = SKColors.White };
                    canvas.DrawRect(w * 0.6f, h * 0.6f, w * 0.015f, w * 0.03f, dark);
                    canvas.DrawRect(w * 0.615f, h * 0.6f, w * 0.015f, w * 0.03f, light);
                })),
            };
            foreach (var (name, make) in edits)
            {
                using var edited = make();
                Try("edit: " + name, false, edited);
                using var smaller = Scaled(edited, 0.5);
                Try("edit: " + name + ", then half size", false, smaller, quality: 85);
            }
        });

        // Photographs taken at different moments that the duplicate hashes would pair if nothing said when they were taken.
        var finder = new DuplicateFinder();
        var dated = everything.AsParallel()
            .Select(path =>
            {
                var file = new ImageFile(path, Path.GetFileName(path), new FileInfo(path).Length, File.GetLastWriteTime(path));
                return (Path: path, Taken: Organising.CaptureDate.GetFromMetadata(file), Signature: ImageSignature.Compute(path));
            })
            .Where(x => x.Taken is not null && x.Signature is not null)
            .OrderBy(x => x.Taken)
            .ToList();
        for (int i = 0; i < dated.Count; i++)
        {
            for (int j = i + 1; j < dated.Count && (dated[j].Taken!.Value - dated[i].Taken!.Value).TotalSeconds <= 10; j++)
            {
                if (dated[j].Taken == dated[i].Taken)
                {
                    continue;
                }
                var match = dated[i].Signature!.CompareUpright(dated[j].Signature!);
                if (match.DifferenceDistance > finder.SimilarityThreshold || match.FrequencyDistance > finder.FrequencyThreshold)
                {
                    continue;
                }
                if (PictureLook.Read(dated[i].Path) is { } first && PictureLook.Read(dated[j].Path) is { } second)
                {
                    // As they are, and as they would be compared if one were a smaller copy.
                    foreach (bool soften in new[] { false, true })
                    {
                        var difference = first.CompareTo(second, soften);
                        outcomes.Add(new Outcome(soften ? "neighbour: another moment, compared as a smaller copy would be" : "neighbour: another moment", false,
                            difference.None || difference.Slight, difference, $"{dated[i].Path} and {Path.GetFileName(dated[j].Path)}"));
                    }
                }
            }
        }

        Console.WriteLine($"{files.Count} photograph(s) copied and edited; {everything.Count} searched for neighbours in time.");
        Console.WriteLine();
        Console.WriteLine($"{"",-62}{"cases",6}{"passed",8}   worst cell (levels), lowest to highest");
        foreach (var kind in outcomes.GroupBy(o => o.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            Console.WriteLine($"{kind.Key,-62}{kind.Count(),6}{kind.Count(o => o.Passed),8}   {kind.Min(o => o.Difference.Peak),5:F1} to {kind.Max(o => o.Difference.Peak):F1}");
        }

        var wrong = outcomes.Where(o => !o.MustPass && o.Passed).ToList();
        var missed = outcomes.Where(o => o.MustPass && !o.Passed).ToList();
        Console.WriteLine();
        Console.WriteLine($"Copies not recognised (left for a person to judge): {missed.Count} of {outcomes.Count(o => o.MustPass)}; "
            + $"{missed.Count(o => o.Difference.Contrast < LookDifference.FullContrast)} of those are of dim or flat pictures, which are held to tighter limits.");
        if (wrong.Count == 0)
        {
            Console.WriteLine($"Nothing that must never happen did: none of {outcomes.Count(o => !o.MustPass)} edits and neighbours passed as a copy.");
            return 0;
        }
        Console.WriteLine($"FAILED: {wrong.Count} passed as a copy and must not:");
        foreach (var o in wrong.Take(40))
        {
            Console.WriteLine($"  {o.Kind}: {o.File} (mean {o.Difference.Mean:F2}, block {o.Difference.Block:F1}, cell {o.Difference.Peak:F1}, colour {o.Difference.Colour:F2}, likeness {o.Difference.Likeness:F3}, contrast {o.Difference.Contrast:F0})");
        }
        return 1;
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }
}
