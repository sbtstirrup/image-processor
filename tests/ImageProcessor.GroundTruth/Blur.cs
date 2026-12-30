using ImageProcessor.Analysis;
using ImageProcessor.Imaging;
using SkiaSharp;

namespace ImageProcessor.GroundTruth;

/// <summary>
/// Measures the blur check (<see cref="FocusMeasure"/>) against pictures whose state is
/// known because they were made here, from photographs that are in focus:
/// <list type="bullet">
/// <item>The background blurred and a subject left sharp, taking up a fifth, a twelfth and a thirtieth of the frame. None may be called blurry.</item>
/// <item>Blurred all over, by a quarter, a half and one per cent of the longer side. From a half per cent up, every one must be called blurry.</item>
/// <item>Shaken: smeared along a line of 0.6, 1.2 and 2.5 per cent of the longer side, at three angles. Reported, since a short smear is a matter of taste.</item>
/// <item>A date printed in the corner of a picture blurred all over. It must still be called blurry.</item>
/// <item>Frames with nothing in them. None may be called blurry.</item>
/// </list>
/// A photograph that is not in focus to begin with is left out. Nothing is written.
/// </summary>
internal static class Blur
{
    /// <summary>The spread up to which a photograph is taken to be in focus, and so fit to make the cases from.</summary>
    private const double InFocus = 3.2;

    /// <summary>Longest side the cases are made at: twice what the check looks at, so that a blur is not made on the grid it is measured on.</summary>
    private const int WorkSize = 2 * FocusMeasure.DecodeSize;

    private enum Must { Nothing, BeBlurry, NotBeBlurry }

    private sealed record Outcome(string Kind, Must Must, Focus Focus, string File)
    {
        public bool Blurry => Focus.Known && Focus.Spread >= BlurDetector.DefaultLimit;
    }

    public static int Run(IReadOnlyList<string> files)
    {
        var outcomes = new List<Outcome>();
        var gate = new object();
        int notInFocus = 0, noSubject = 0;

        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, path =>
        {
            using var full = ImageDecoder.Decode(path, WorkSize);
            if (full is null)
            {
                return;
            }
            int longer = Math.Max(full.Width, full.Height);
            if (Measure(full) is not { } sound || !sound.Known || sound.Spread > InFocus)
            {
                Interlocked.Increment(ref notInFocus);
                return;
            }

            void Try(string kind, Must must, SKBitmap picture)
            {
                if (Measure(picture) is { } focus)
                {
                    lock (gate) outcomes.Add(new Outcome(kind, must, focus, path));
                }
            }

            Try("in focus: as it is", Must.NotBeBlurry, full);

            using var soft = Blurred(full, longer * 0.006f, longer * 0.006f);
            foreach (var (name, share) in new[] { ("a fifth", 0.20), ("a twelfth", 0.083), ("a thirtieth", 0.033) })
            {
                if (Subject(full, share) is not { } centre)
                {
                    Interlocked.Increment(ref noSubject);
                    continue;
                }
                using var bokeh = soft.Copy();
                using (var canvas = new SKCanvas(bokeh))
                {
                    float rx = (float)(full.Width * Math.Sqrt(share / Math.PI)), ry = (float)(full.Height * Math.Sqrt(share / Math.PI));
                    canvas.ClipRoundRect(new SKRoundRect(new SKRect(centre.X - rx, centre.Y - ry, centre.X + rx, centre.Y + ry), rx, ry), SKClipOperation.Intersect, antialias: true);
                    canvas.DrawBitmap(full, 0, 0, SKSamplingOptions.Default);
                }
                Try($"in focus: background blurred, subject {name} of the frame", Must.NotBeBlurry, bokeh);
            }

            foreach (var (name, share, must) in new[] { ("a quarter of one per cent", 0.0025f, Must.Nothing), ("half of one per cent", 0.005f, Must.BeBlurry), ("one per cent", 0.01f, Must.BeBlurry) })
            {
                using var blurred = Blurred(full, longer * share, longer * share);
                Try($"blurred all over by {name} of the longer side", must, blurred);
            }

            foreach (var (name, share) in new[] { ("0.6", 0.006f), ("1.2", 0.012f), ("2.5", 0.025f) })
            {
                foreach (int angle in new[] { 0, 30, 90 })
                {
                    using var shaken = Smeared(full, Math.Max(2, (int)Math.Round(longer * share)), angle);
                    Try($"shaken along {name} per cent of the longer side", Must.Nothing, shaken);
                }
            }

            using (var dated = Blurred(full, longer * 0.005f, longer * 0.005f))
            {
                PrintDate(dated);
                Try("blurred all over, with a date printed in the corner", Must.BeBlurry, dated);
            }
            using (var dated = full.Copy())
            {
                PrintDate(dated);
                Try("in focus, with a date printed in the corner", Must.NotBeBlurry, dated);
            }
            using (var away = Blurred(full, longer * 0.04f, longer * 0.04f))
            {
                Try("blurred away, by four per cent of the longer side", Must.Nothing, away);
            }
        });

        // Frames with nothing in them to be in or out of focus.
        foreach (var (name, paint) in new (string, Action<SKCanvas, int, int>)[]
        {
            ("black", (canvas, _, _) => canvas.Clear(new SKColor(6, 6, 8))),
            ("grey", (canvas, _, _) => canvas.Clear(new SKColor(128, 128, 128))),
            ("a dim sky", (canvas, w, h) =>
            {
                using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h), [new SKColor(70, 90, 130), new SKColor(120, 135, 160)], SKShaderTileMode.Clamp);
                using var p = new SKPaint { Shader = shader };
                canvas.DrawRect(0, 0, w, h, p);
            }),
            ("a horizon", (canvas, w, h) =>
            {
                canvas.Clear(new SKColor(200, 215, 235));
                using var p = new SKPaint { Color = new SKColor(20, 30, 40) };
                canvas.DrawRect(0, h * 0.6f, w, h * 0.4f, p);
            }),
        })
        {
            using var frame = new SKBitmap(new SKImageInfo(WorkSize, WorkSize * 3 / 4, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(frame))
            {
                paint(canvas, frame.Width, frame.Height);
            }
            if (Measure(frame) is { } focus)
            {
                outcomes.Add(new Outcome($"nothing in it: {name}", Must.NotBeBlurry, focus, "(made here)"));
            }
        }

        int photographs = outcomes.Count(o => o.Kind == "in focus: as it is");
        Console.WriteLine($"{photographs} photograph(s) in focus; {notInFocus} left out as not in focus to begin with (a spread over {InFocus}). Blurry means a spread of {BlurDetector.DefaultLimit} or more.");
        if (noSubject > 0)
        {
            Console.WriteLine($"{noSubject} background-blurred case(s) not made: the photograph had no part of that size with enough in it to be a subject.");
        }
        Console.WriteLine();
        Console.WriteLine($"{"",-66}{"cases",6}{"blurry",8}{"unjudged",10}   spread, lowest / middle / highest");
        foreach (var kind in outcomes.GroupBy(o => o.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var known = kind.Where(o => o.Focus.Known).Select(o => o.Focus.Spread).Order().ToList();
            string spread = known.Count == 0 ? "" : $"{known[0],5:F1} / {known[known.Count / 2]:F1} / {known[^1]:F1}";
            Console.WriteLine($"{kind.Key,-66}{kind.Count(),6}{kind.Count(o => o.Blurry),8}{kind.Count(o => !o.Focus.Known),10}   {spread}");
        }

        // Not judged is never wrong: a picture with little light and shade in it, blurred, has
        // nothing left to judge by, and the check then says nothing rather than guess.
        var wrong = outcomes.Where(o => (o.Must == Must.NotBeBlurry && o.Blurry) || (o.Must == Must.BeBlurry && o.Focus.Known && !o.Blurry)).ToList();
        int silent = outcomes.Count(o => o.Must == Must.BeBlurry && !o.Focus.Known);
        Console.WriteLine();
        if (wrong.Count == 0)
        {
            Console.WriteLine($"Nothing that must never happen did: of {outcomes.Count(o => o.Must == Must.NotBeBlurry)} pictures with something in focus or nothing in them none was called blurry, and of {outcomes.Count(o => o.Must == Must.BeBlurry)} blurred all over every one was, but for {silent} with too little left in them to judge.");
            return 0;
        }
        Console.WriteLine($"FAILED: {wrong.Count} judged wrongly:");
        foreach (var o in wrong.Take(40))
        {
            Console.WriteLine($"  {o.Kind}: {o.File} ({(o.Focus.Known ? $"spread {o.Focus.Spread:F2}" : "not judged")}, {o.Focus.Parts} part(s))");
        }
        return 1;
    }

    /// <summary>The focus of the picture as the check would find it in a file: saved, and read back at the size the check reads at.</summary>
    private static Focus? Measure(SKBitmap picture)
    {
        using var image = SKImage.FromBitmap(picture);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        using var decoded = ImageDecoder.Decode(data.ToArray(), FocusMeasure.DecodeSize, out _);
        return decoded is null ? null : FocusMeasure.Measure(decoded);
    }

    private static SKBitmap Blurred(SKBitmap source, float sigmaX, float sigmaY)
    {
        var result = new SKBitmap(source.Info);
        using var canvas = new SKCanvas(result);
        using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigmaX, sigmaY, SKShaderTileMode.Clamp) };
        canvas.DrawBitmap(source, 0, 0, SKSamplingOptions.Default, paint);
        return result;
    }

    /// <summary>The picture as a camera moving steadily along a line during the exposure would have taken it.</summary>
    private static SKBitmap Smeared(SKBitmap source, int length, double degrees)
    {
        int width = source.Width, height = source.Height;
        using var bgra = source.ColorType == SKColorType.Bgra8888 ? null : source.Copy(SKColorType.Bgra8888);
        var from = (bgra ?? source).GetPixelSpan();
        var sums = new float[width * height * 4];
        double dx = Math.Cos(degrees * Math.PI / 180), dy = Math.Sin(degrees * Math.PI / 180);
        for (int k = 0; k < length; k++)
        {
            double offset = k - (length - 1) / 2.0;
            int ox = (int)Math.Round(offset * dx), oy = (int)Math.Round(offset * dy);
            for (int y = 0; y < height; y++)
            {
                int sy = Math.Clamp(y + oy, 0, height - 1);
                for (int x = 0; x < width; x++)
                {
                    int sx = Math.Clamp(x + ox, 0, width - 1), s = (sy * width + sx) * 4, d = (y * width + x) * 4;
                    sums[d] += from[s];
                    sums[d + 1] += from[s + 1];
                    sums[d + 2] += from[s + 2];
                }
            }
        }

        var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var to = result.GetPixelSpan();
        for (int i = 0; i < sums.Length; i += 4)
        {
            to[i] = (byte)(sums[i] / length + 0.5f);
            to[i + 1] = (byte)(sums[i + 1] / length + 0.5f);
            to[i + 2] = (byte)(sums[i + 2] / length + 0.5f);
            to[i + 3] = 255;
        }
        return result;
    }

    /// <summary>
    /// Where a subject taking up <paramref name="share"/> of the frame would sit: the place
    /// with the most sharp squares around it. Null if no place has enough of them for the
    /// subject to be told from a blur, which is true of a subject with nothing in it.
    /// </summary>
    private static SKPoint? Subject(SKBitmap full, double share)
    {
        using var image = SKImage.FromBitmap(full);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        using var decoded = ImageDecoder.Decode(data.ToArray(), FocusMeasure.DecodeSize, out _);
        if (decoded is null)
        {
            return null;
        }
        var sharp = FocusMeasure.Squares(GrayImage.FromBitmap(decoded)).Where(s => s.Spread <= InFocus).ToList();
        double rx = decoded.Width * Math.Sqrt(share / Math.PI) - FocusMeasure.Cell * 1.25, ry = decoded.Height * Math.Sqrt(share / Math.PI) - FocusMeasure.Cell * 1.25;
        if (rx <= 0 || ry <= 0)
        {
            return null;
        }

        int best = 0;
        SKPoint? centre = null;
        foreach (var candidate in sharp)
        {
            double cx = candidate.X + FocusMeasure.Cell, cy = candidate.Y + FocusMeasure.Cell;
            int inside = sharp.Count(s => Math.Pow((s.X + FocusMeasure.Cell - cx) / rx, 2) + Math.Pow((s.Y + FocusMeasure.Cell - cy) / ry, 2) <= 1);
            if (inside > best)
            {
                best = inside;
                centre = new SKPoint((float)(cx * full.Width / decoded.Width), (float)(cy * full.Height / decoded.Height));
            }
        }
        return best > FocusMeasure.Sharpest ? centre : null;
    }

    /// <summary>
    /// Prints a date in the bottom right corner along the longer side, the way a compact
    /// camera does: a twentieth of the height of its 4:3 frame, which is the share of the
    /// longer side used here whatever shape the picture has been cut to since.
    /// </summary>
    private static void PrintDate(SKBitmap picture)
    {
        using var canvas = new SKCanvas(picture);
        float shorter = Math.Max(picture.Width, picture.Height) * 0.75f;
        using var font = new SKFont(SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold) ?? SKTypeface.Default, shorter * 0.05f);
        using var paint = new SKPaint { Color = new SKColor(255, 150, 20), IsAntialias = true };
        if (picture.Height > picture.Width)
        {
            // Held upright: the camera still prints along its own longer side.
            canvas.Translate(picture.Width, picture.Height);
            canvas.RotateDegrees(-90);
            canvas.DrawText("24 11 2007  20:03", shorter * 0.03f + font.MeasureText("24 11 2007  20:03"), -shorter * 0.03f, SKTextAlign.Right, font, paint);
            return;
        }
        canvas.DrawText("24 11 2007  20:03", picture.Width - shorter * 0.03f, picture.Height - shorter * 0.03f, SKTextAlign.Right, font, paint);
    }
}
